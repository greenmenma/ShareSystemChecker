using Xunit;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Tests.Batch;

public class LongRunningQueryIntegrationTests
{
    [Fact]
    public async Task LongRunningQuery_finds_session_reading_target_db_via_three_part_name()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);

        // master に接続し、対象 DB を 3 部構成名で参照したまま WAITFOR で待つ
        await using var reader = await db.OpenMasterAsync("ssc-test-longrun");
        var spid = await TempDatabase.ScalarAsync<short>(reader, "SELECT @@SPID");
        var running = Task.Run(async () =>
        {
            try
            {
                await TempDatabase.ExecAsync(reader, $"""
                    BEGIN TRAN;
                    SELECT COUNT(*) FROM [{db.Name}].dbo.T WITH (HOLDLOCK);
                    WAITFOR DELAY '00:00:20';
                    COMMIT;
                    """, 60);
            }
            catch (Exception) { /* 片付け時の切断は無視 */ }
        }, TestContext.Current.CancellationToken);

        try
        {
            var query = new LongRunningQuery(baseConn);
            IReadOnlyList<(ShareSystemChecker.Batch.Incidents.SessionSnapshot Session, long ElapsedMs)> found = [];
            var limit = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < limit)
            {
                found = await query.FindAsync(db.Name, 0, CancellationToken.None);
                if (found.Any(f => f.Session.Spid == spid)) break;
                await Task.Delay(300, TestContext.Current.CancellationToken);
            }

            var hit = Assert.Single(found, f => f.Session.Spid == spid);
            Assert.Equal("ssc-test-longrun", hit.Session.ProgramName);
            Assert.NotNull(hit.Session.LoginTime);
            Assert.NotNull(hit.Session.RequestStart);
            Assert.Contains("WAITFOR", hit.Session.SqlText);
            Assert.True(hit.ElapsedMs >= 0);
            // 自分自身（ShareSystemChecker の接続）は含めない
            Assert.DoesNotContain(found, f => f.Session.ProgramName?.StartsWith("ShareSystemChecker") == true);

            // 閾値より短いものは返さない
            var none = await query.FindAsync(db.Name, 10, CancellationToken.None);
            Assert.DoesNotContain(none, f => f.Session.Spid == spid);
        }
        finally
        {
            await using (var killer = await db.OpenMasterAsync())
            {
                try { await TempDatabase.ExecAsync(killer, $"KILL {spid}"); } catch (Microsoft.Data.SqlClient.SqlException) { }
            }
            await running;
        }
    }

    [Fact]
    public async Task LiveSessionQuery_reports_write_activity_for_open_insert_transaction()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);
        var live = new LiveSessionQuery(baseConn);

        // 書き込み中：INSERT したままのトランザクション
        await using var writer = await db.OpenAsync("ssc-test-writer");
        var writerSpid = await TempDatabase.ScalarAsync<short>(writer, "SELECT @@SPID");
        await TempDatabase.ExecAsync(writer, "BEGIN TRAN; INSERT dbo.T (Id, Val) VALUES (100, N'w');");

        var w = await live.GetAsync(writerSpid, db.Name, CancellationToken.None);
        Assert.NotNull(w);
        Assert.Equal(writerSpid, w.Spid);
        Assert.True(w.HasWriteActivity);
        Assert.False(w.IsBlockingSchemaModWaiter);
        Assert.NotEqual(default, w.LoginTime);
        Assert.NotNull(w.LastRequestStart);
        await TempDatabase.ExecAsync(writer, "ROLLBACK;");

        // 対象 DB を使っていないセッション・存在しない spid は null
        await using var other = await db.OpenMasterAsync("ssc-test-other");
        var otherSpid = await TempDatabase.ScalarAsync<short>(other, "SELECT @@SPID");
        Assert.Null(await live.GetAsync(otherSpid, db.Name, CancellationToken.None));
        Assert.Null(await live.GetAsync(32000, db.Name, CancellationToken.None));

        // 読み取りのみで Sch-M 待ち（ALTER TABLE）を待たせている側
        await using var blocking = await SchemaModBlocking.StartAsync(db);
        LiveSessionState? h = null;
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < limit)
        {
            h = await live.GetAsync(blocking.HolderSpid, db.Name, CancellationToken.None);
            if (h?.IsBlockingSchemaModWaiter == true) break;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.NotNull(h);
        Assert.True(h.IsBlockingSchemaModWaiter);
        Assert.False(h.HasWriteActivity);

        // 待たされている側自身はブロック元ではない
        var waiter = await live.GetAsync(blocking.WaiterSpid, db.Name, CancellationToken.None);
        Assert.NotNull(waiter);
        Assert.False(waiter.IsBlockingSchemaModWaiter);
    }
}
