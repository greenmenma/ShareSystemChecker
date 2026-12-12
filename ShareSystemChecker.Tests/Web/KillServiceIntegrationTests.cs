using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Tests.Batch;
using ShareSystemChecker.Web.Server.History;
using ShareSystemChecker.Web.Server.Infrastructure;
using ShareSystemChecker.Web.Server.Sessions;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

/// <summary>セッション一覧（対象 DB の判定・書き込みの印）と、切断前の安全確認の統合テスト。</summary>
public class KillServiceIntegrationTests
{
    [Fact]
    public async Task SessionQuery_and_KillService_follow_safety_rules()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var monitored = await TempDatabase.CreateAsync(baseConn);
        await using var checker = await TempDatabase.CreateAsync(baseConn);
        await using (var c = await checker.OpenAsync())
            await CheckerSchema.EnsureAsync(c, ct);

        // 読み取り：master から 3 部構成名で参照し、行の S ロックを保持（現在の DB は対象外だがロックで対象と判定される）
        await using var reader = await monitored.OpenMasterAsync("ssc-test-reader");
        await TempDatabase.ExecAsync(reader, $"BEGIN TRAN; SELECT Val FROM [{monitored.Name}].dbo.T WITH (HOLDLOCK) WHERE Id = 1;");
        // 書き込み：別の行を更新したままトランザクションを開いておく
        await using var writer = await monitored.OpenAsync("ssc-test-writer");
        await TempDatabase.ExecAsync(writer, "BEGIN TRAN; UPDATE dbo.T SET Val = N'y' WHERE Id = 5;");
        // 対象 DB を使っていないセッション
        await using var other = await monitored.OpenMasterAsync("ssc-test-other");

        var readerSpid = await SpidAsync(reader);
        var writerSpid = await SpidAsync(writer);
        var otherSpid = await SpidAsync(other);

        var query = new SessionQuery(monitored.ConnectionString, monitored.Name);
        var rows = (await query.ListAsync(ct)).ToDictionary(r => r.Spid);
        Assert.True(rows.ContainsKey(readerSpid));
        Assert.True(rows.ContainsKey(writerSpid));
        Assert.False(rows.ContainsKey(otherSpid));
        Assert.False(rows[readerSpid].HasWriteActivity);
        Assert.True(rows[writerSpid].HasWriteActivity);
        Assert.Equal(1, rows[writerSpid].OpenTranCount);
        // 本ツール自身の接続（ShareSystemChecker.Web）は一覧に出ない
        Assert.DoesNotContain(rows.Values, r => r.ProgramName?.StartsWith("ShareSystemChecker", StringComparison.Ordinal) == true);

        var kill = new KillService(query, new OperationLogStore(checker.ConnectionString), NullLogger<KillService>.Instance);

        // 書き込み中は確認なしでは拒否（409）、セッションは生きている
        var w = await kill.KillAsync(writerSpid, new KillRequest(rows[writerSpid].LoginTime, false, null), "TEST\\admin", ct);
        Assert.Equal(KillCheck.NeedsWriterConfirm, w.Result);
        Assert.Equal(409, w.HttpStatus);
        Assert.Contains("書き込み、または更新ロックを保持しています", w.Message);
        Assert.Equal(writerSpid, await SpidAsync(writer));

        // ログイン時刻が違う（spid 再利用）→ 拒否
        var reused = await kill.KillAsync(readerSpid, new KillRequest(rows[readerSpid].LoginTime.AddMinutes(-5), false, null), "TEST\\admin", ct);
        Assert.Equal(KillCheck.Reused, reused.Result);

        // 対象 DB を使っていない → 拒否
        var notTarget = await kill.KillAsync(otherSpid, new KillRequest(DateTime.Now, false, null), "TEST\\admin", ct);
        Assert.Equal(KillCheck.NotTargetDb, notTarget.Result);
        Assert.Equal(otherSpid, await SpidAsync(other));

        // 読み取りは確認なしで切断できる
        var ok = await kill.KillAsync(readerSpid, new KillRequest(rows[readerSpid].LoginTime, false, "テスト"), "TEST\\admin", ct);
        Assert.Equal(KillCheck.Ok, ok.Result);
        Assert.Equal(200, ok.HttpStatus);
        await Assert.ThrowsAnyAsync<Exception>(() => SpidAsync(reader));

        // 拒否も含めて操作ログに残る
        await using var log = await checker.OpenAsync();
        Assert.Equal(4, await TempDatabase.ScalarAsync<int>(log, "SELECT COUNT(*) FROM chk.OperationLog WHERE Action = N'Kill' AND UserName = N'TEST\\admin'"));
        Assert.Equal(1, await TempDatabase.ScalarAsync<int>(log, "SELECT COUNT(*) FROM chk.OperationLog WHERE Action = N'Kill' AND Succeeded = 1"));

        await TempDatabase.ExecAsync(writer, "IF @@TRANCOUNT > 0 ROLLBACK;");
    }

    [Fact]
    public async Task SessionQuery_and_KillService_reject_missing_target_db()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConn = TempDatabase.RequireBaseConnectionString();
        await using var monitored = await TempDatabase.CreateAsync(baseConn);
        await using var checker = await TempDatabase.CreateAsync(baseConn);
        await using (var c = await checker.OpenAsync())
            await CheckerSchema.EnsureAsync(c, ct);
        await using var victim = await monitored.OpenAsync("ssc-test-victim");
        var victimSpid = await SpidAsync(victim);

        // DB 名が存在しない・空 → 一覧も切断も TargetDbNotFoundException（API では 503）
        var missing = new SessionQuery(monitored.ConnectionString, "ssc_no_such_db");
        await Assert.ThrowsAsync<TargetDbNotFoundException>(() => missing.ListAsync(ct));
        var empty = new SessionQuery(monitored.ConnectionString, "");
        await Assert.ThrowsAsync<TargetDbNotFoundException>(() => empty.ListAsync(ct));

        var kill = new KillService(missing, new OperationLogStore(checker.ConnectionString), NullLogger<KillService>.Instance);
        await Assert.ThrowsAsync<TargetDbNotFoundException>(() =>
            kill.KillAsync(victimSpid, new KillRequest(DateTime.Now, true, null), "TEST\\admin", ct));

        // 切断されておらず、失敗は操作ログに残る
        Assert.Equal(victimSpid, await SpidAsync(victim));
        await using var log = await checker.OpenAsync();
        Assert.Equal(1, await TempDatabase.ScalarAsync<int>(log, "SELECT COUNT(*) FROM chk.OperationLog WHERE Action = N'Kill' AND Succeeded = 0"));
    }

    private static async Task<int> SpidAsync(SqlConnection conn) =>
        await TempDatabase.ScalarAsync<short>(conn, "SELECT @@SPID");
}
