using Microsoft.Data.SqlClient;
using Xunit;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;

namespace ShareSystemChecker.Tests.Batch;

public class CheckerRepositoryIntegrationTests
{
    private static Incident NewIncident(string key, IncidentKind kind, DateTime at) => new()
    {
        Kind = kind,
        IncidentKey = key,
        StartedAtUtc = at,
        LastSeenAtUtc = at,
        MaxDurationMs = 1000,
        MaxBlockedCount = 2,
        Spid = 55,
        LoginName = "user1",
        HostName = "host1",
        ProgramName = "app1",
        LoginTime = at.AddMinutes(-5),
        RequestStart = at.AddMinutes(-1),
        SqlText = "SELECT 1",
        BlockedSqlText = "DROP TABLE x",
    };

    private static ProcessInfo Proc(int spid) =>
        new(spid, "u", "h", "a", null, null, "S", "OBJECT: 5:1:0", 6000, "SELECT 1", 5);

    [Fact]
    public async Task SaveAsync_round_trips_incidents_and_other_tables()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var db = await TempDatabase.CreateAsync(baseConn);
        await using (var conn = await db.OpenAsync())
            await CheckerSchema.EnsureAsync(conn, CancellationToken.None);
        var repo = new CheckerRepository(db.ConnectionString);
        var ct = CancellationToken.None;
        var t0 = new DateTime(2026, 12, 11, 1, 2, 3, 456, DateTimeKind.Utc);

        Assert.Empty(await repo.GetOpenIncidentsAsync(ct));

        // 新規 2 件 → Id が採番される
        var a = NewIncident("B:55:a", IncidentKind.Blocking, t0);
        var b = NewIncident("L:56:b", IncidentKind.LongRunning, t0);
        await repo.SaveAsync(new TrackerResult([a, b], [], []), ct);
        Assert.True(a.Id > 0);
        Assert.True(b.Id > 0);
        Assert.NotEqual(a.Id, b.Id);

        var open = await repo.GetOpenIncidentsAsync(ct);
        Assert.Equal(2, open.Count);
        var a2 = Assert.Single(open, i => i.Id == a.Id);
        Assert.Equal("B:55:a", a2.IncidentKey);
        Assert.Equal(IncidentKind.Blocking, a2.Kind);
        Assert.Equal(t0, a2.StartedAtUtc);
        Assert.Equal(DateTimeKind.Utc, a2.StartedAtUtc.Kind);
        Assert.Equal(1000, a2.MaxDurationMs);
        Assert.Equal(2, a2.MaxBlockedCount);
        Assert.Equal("user1", a2.LoginName);
        Assert.Equal("DROP TABLE x", a2.BlockedSqlText);
        Assert.Equal(a.LoginTime, a2.LoginTime);
        Assert.Null(a2.NotifiedKind);
        Assert.Null(a2.EndedAtUtc);

        // 通知済みの記録
        await repo.MarkNotifiedAsync(a.Id, IncidentKind.Blocking, t0.AddSeconds(10), ct);

        // 更新（昇格・延長）と終了
        a2.Kind = IncidentKind.UpdateBlocked;
        a2.LastSeenAtUtc = t0.AddMinutes(1);
        a2.MaxDurationMs = 60000;
        var b2 = open.Single(i => i.Id == b.Id);
        b2.EndedAtUtc = b2.LastSeenAtUtc;
        await repo.SaveAsync(new TrackerResult([a2, b2], [], [b2]), ct);

        open = await repo.GetOpenIncidentsAsync(ct);
        var a3 = Assert.Single(open);
        Assert.Equal(a.Id, a3.Id);
        Assert.Equal(IncidentKind.UpdateBlocked, a3.Kind);
        Assert.Equal(t0.AddMinutes(1), a3.LastSeenAtUtc);
        Assert.Equal(60000, a3.MaxDurationMs);
        // SaveAsync は通知列を上書きしない
        Assert.Equal(t0.AddSeconds(10), a3.LastNotifiedAtUtc);
        Assert.Equal(IncidentKind.Blocking, a3.NotifiedKind);
        Assert.Equal(1, a3.NotifyCount);

        // 終了後に同じキーで新しいインシデントを作れる
        var b3 = NewIncident("L:56:b", IncidentKind.LongRunning, t0.AddMinutes(10));
        await repo.SaveAsync(new TrackerResult([b3], [], []), ct);
        Assert.NotEqual(b.Id, b3.Id);

        // 同じキーの「新規作成」と「旧インシデントの終了」が 1 回の Save に入り、新規が先に並んでいても一意制約に違反しない
        var c = NewIncident("B:70:c", IncidentKind.Blocking, t0);
        await repo.SaveAsync(new TrackerResult([c], [], []), ct);
        c.EndedAtUtc = c.LastSeenAtUtc;
        var c2 = NewIncident("B:70:c", IncidentKind.Blocking, t0.AddMinutes(20));
        await repo.SaveAsync(new TrackerResult([c2, c], [], [c]), ct);
        Assert.True(c2.Id > c.Id);
        var openC = (await repo.GetOpenIncidentsAsync(ct)).Where(i => i.IncidentKey == "B:70:c").ToList();
        Assert.Equal(c2.Id, Assert.Single(openC).Id);

        // 生イベント：連鎖の head のキーで Incident に結び付ける（一致しなければ null）
        var xml = "<event name=\"blocked_process_report\"><data name=\"database_id\"><value>5</value></data></event>";
        var r1 = new BlockedProcessReport(t0, 5, 7, Proc(60), Proc(55), xml);
        var r2 = new BlockedProcessReport(t0, 5, 7, Proc(61), Proc(99), xml);
        var keyOf55 = DetectionFactory.FromChain(BlockingChainBuilder.Build([r1]).Single()).Key;
        await repo.AddBlockingEventsAsync([r1, r2], new Dictionary<string, long> { [keyOf55] = a.Id }, ct);

        await using (var conn = await db.OpenAsync())
        {
            Assert.Equal(2, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.BlockingEvent"));
            Assert.Equal(a.Id, await TempDatabase.ScalarAsync<long>(conn, "SELECT IncidentId FROM chk.BlockingEvent WHERE BlockedSpid = 60 AND BlockingSpid = 55 AND MonitorLoop = 7"));
            Assert.Equal(1, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.BlockingEvent WHERE BlockingSpid = 99 AND IncidentId IS NULL"));
            Assert.Equal(1, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.BlockingEvent WHERE EventXml.exist('/event[@name=\"blocked_process_report\"]') = 1 AND EventTimeUtc = '2026-12-11T01:02:03.456' AND BlockedSpid = 60"));
        }

        // XE 読み取り位置
        Assert.Equal((null, null), await repo.GetXeReadStateAsync(ct));
        await repo.SetXeReadStateAsync("/x/a_0_1.xel", 1024, ct);
        await repo.SetXeReadStateAsync("/x/a_0_2.xel", 2048, ct);
        Assert.Equal(("/x/a_0_2.xel", 2048L), await repo.GetXeReadStateAsync(ct));

        // 監視設定は Web が書く。未設定なら null
        Assert.Null(await repo.GetMonitorSettingAsync(ct));
        await using (var conn = await db.OpenAsync())
            await TempDatabase.ExecAsync(conn, "INSERT chk.MonitorSetting VALUES (1, 20, N'/var/opt/mssql/log/ShareSystemChecker_Blocking.xel', 7, '2026-12-11T00:00:00', N'admin')");
        var ms = await repo.GetMonitorSettingAsync(ct);
        Assert.NotNull(ms);
        Assert.Equal(20, ms.OriginalThresholdSeconds);
        Assert.Equal("/var/opt/mssql/log/ShareSystemChecker_Blocking.xel", ms.XeFilePath);
        Assert.Equal(7, ms.DatabaseId);
        Assert.Equal("admin", ms.EnabledBy);

        // メール・操作ログ・ハートビート
        await repo.AddMailLogAsync(a.Id, "a@example.com", "件名", false, "エラー", ct);
        await repo.AddOperationAsync("Batch(自動)", "AutoKill",
            new SessionSnapshot(55, "user1", "host1", "app1", null, null, "SELECT 1"), "理由", true, null, ct);
        await repo.AddOperationAsync("Batch(自動)", "Enable", null, null, true, null, ct);
        await repo.HeartbeatAsync("host1", "1.0", "{}", ct);
        await repo.HeartbeatAsync("host2", "1.1", "{\"a\":1}", ct);
        await using (var conn = await db.OpenAsync())
        {
            Assert.Equal(1, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.MailLog WHERE Succeeded = 0 AND Error = N'エラー'"));
            Assert.Equal(1, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.OperationLog WHERE Spid = 55 AND TargetLogin = N'user1'"));
            Assert.Equal(2, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.OperationLog"));
            Assert.Equal("host2", await TempDatabase.ScalarAsync<string>(conn, "SELECT HostName FROM chk.BatchStatus WHERE Id = 1"));
        }

        // 保持期間：古い行（終了済みインシデント・イベント・ログ）を消す。open なインシデントは残す
        await using (var conn = await db.OpenAsync())
            await TempDatabase.ExecAsync(conn, """
                UPDATE chk.Incident SET StartedAtUtc = DATEADD(day, -400, SYSUTCDATETIME()), LastSeenAtUtc = DATEADD(day, -400, SYSUTCDATETIME()), EndedAtUtc = CASE WHEN EndedAtUtc IS NULL THEN NULL ELSE DATEADD(day, -400, SYSUTCDATETIME()) END;
                UPDATE chk.BlockingEvent SET ReceivedAtUtc = DATEADD(day, -400, SYSUTCDATETIME()), EventTimeUtc = DATEADD(day, -400, SYSUTCDATETIME());
                UPDATE chk.MailLog SET AtUtc = DATEADD(day, -400, SYSUTCDATETIME());
                """);
        var purged = await repo.PurgeAsync(180, ct);
        Assert.True(purged >= 5);
        open = await repo.GetOpenIncidentsAsync(ct);
        Assert.Equal(3, open.Count); // a・b3・c2 は終了していないので残す
        await using (var conn = await db.OpenAsync())
        {
            Assert.Equal(0, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.Incident WHERE EndedAtUtc IS NOT NULL"));
            Assert.Equal(0, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.MailLog"));
            Assert.Equal(2, await TempDatabase.ScalarAsync<int>(conn, "SELECT COUNT(*) FROM chk.OperationLog"));
        }
        SqlConnection.ClearAllPools();
    }
}
