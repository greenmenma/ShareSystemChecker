using Microsoft.Data.SqlClient;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Tests.Batch;
using ShareSystemChecker.Web.Server.Monitoring;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

/// <summary>
/// 監視の有効化・無効化の統合テスト。サーバー全体の設定（blocked process threshold）と
/// 拡張イベントセッション ShareSystemChecker_Blocking を操作するので、終了時に必ず元へ戻す。
/// </summary>
[Collection(ServerSettingsCollection.Name)]
public class MonitorSetupIntegrationTests
{
    private const string SessionName = "ShareSystemChecker_Blocking";

    [Fact]
    public async Task MonitorSetup_enable_disable_roundtrip_restores_threshold()
    {
        var baseConn = TempDatabase.RequireBaseConnectionString();

        await using var master = new SqlConnection(baseConn);
        await master.OpenAsync(TestContext.Current.CancellationToken);
        // 既に同名のセッションがあるサーバーでは、他の利用者の監視を壊さないようスキップする
        var preexisting = await TempDatabase.ScalarAsync<int>(master,
            $"SELECT COUNT(*) FROM sys.server_event_sessions WHERE name = N'{SessionName}'");
        Assert.SkipWhen(preexisting > 0, "テスト用サーバーに既に ShareSystemChecker_Blocking があるためスキップ");

        var origShowAdvanced = await ConfigAsync(master, "show advanced options");
        var origThreshold = await ConfigAsync(master, "blocked process threshold (s)");

        await using var monitored = await TempDatabase.CreateAsync(baseConn);
        await using var checker = await CreateCheckerDbAsync(baseConn);
        try
        {
            // 元の threshold を 0 にしておく
            await SetThresholdAsync(master, 0, origShowAdvanced);

            var svc = new MonitorSetupService(monitored.ConnectionString, checker.ConnectionString, monitored.Name, 10);

            var before = await svc.GetStatusAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, before.ThresholdSeconds);
            Assert.False(before.SessionExists);

            // 1 回目の有効化：threshold 10・セッション稼働・show advanced options は元のまま
            var enabled = await svc.EnableAsync("TEST\\user1", TestContext.Current.CancellationToken);
            Assert.Equal(10, enabled.ThresholdSeconds);
            Assert.True(enabled.SessionExists);
            Assert.True(enabled.SessionRunning);
            Assert.NotNull(enabled.XeFilePath);
            Assert.EndsWith("ShareSystemChecker_Blocking.xel", enabled.XeFilePath);
            Assert.Equal("TEST\\user1", enabled.EnabledBy);
            Assert.Equal(origShowAdvanced, await ConfigAsync(master, "show advanced options"));

            // 拡張イベントのフィルターは監視対象 DB の database_id
            var dbId = await TempDatabase.ScalarAsync<int>(master, $"SELECT CAST(DB_ID(N'{monitored.Name}') AS int)");
            var predicate = await TempDatabase.ScalarAsync<string>(master, $"""
                SELECT CAST(e.predicate AS nvarchar(4000)) FROM sys.server_event_session_events AS e
                JOIN sys.server_event_sessions AS s ON s.event_session_id = e.event_session_id
                WHERE s.name = N'{SessionName}'
                """);
            Assert.Contains(dbId.ToString(System.Globalization.CultureInfo.InvariantCulture), predicate);

            // 2 回目の有効化：作り直さず 1 セッションのまま、記録した元の値（0）も上書きしない
            var again = await svc.EnableAsync("TEST\\user2", TestContext.Current.CancellationToken);
            Assert.Equal(10, again.ThresholdSeconds);
            Assert.True(again.SessionRunning);
            Assert.Equal(1, await TempDatabase.ScalarAsync<int>(master,
                $"SELECT COUNT(*) FROM sys.server_event_sessions WHERE name = N'{SessionName}'"));
            await using (var c = await OpenAsync(checker.ConnectionString))
            {
                Assert.Equal(0, await TempDatabase.ScalarAsync<int>(c, "SELECT OriginalThresholdSeconds FROM chk.MonitorSetting WHERE Id = 1"));
            }

            // 無効化：threshold は元の 0、セッションなし、MonitorSetting の行（ファイルパス）は残る
            var disabled = await svc.DisableAsync("TEST\\user1", TestContext.Current.CancellationToken);
            Assert.Equal(0, disabled.ThresholdSeconds);
            Assert.False(disabled.SessionExists);
            Assert.False(disabled.SessionRunning);
            Assert.NotNull(disabled.XeFilePath);
            Assert.Equal(origShowAdvanced, await ConfigAsync(master, "show advanced options"));

            // 操作ログ：Enable 2 件・Disable 1 件、すべて成功
            await using (var c = await OpenAsync(checker.ConnectionString))
            {
                Assert.Equal(2, await TempDatabase.ScalarAsync<int>(c, "SELECT COUNT(*) FROM chk.OperationLog WHERE Action = N'Enable' AND Succeeded = 1"));
                Assert.Equal(1, await TempDatabase.ScalarAsync<int>(c, "SELECT COUNT(*) FROM chk.OperationLog WHERE Action = N'Disable' AND Succeeded = 1"));
            }
        }
        finally
        {
            // サーバー全体の設定を必ず元に戻す
            await TempDatabase.ExecAsync(master, $"""
                IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'{SessionName}') DROP EVENT SESSION [{SessionName}] ON SERVER;
                EXEC sp_configure 'show advanced options', 1; RECONFIGURE;
                EXEC sp_configure 'blocked process threshold (s)', {origThreshold}; RECONFIGURE;
                EXEC sp_configure 'show advanced options', {origShowAdvanced}; RECONFIGURE;
                """);
        }
    }

    private static async Task<int> ConfigAsync(SqlConnection conn, string name) =>
        await TempDatabase.ScalarAsync<int>(conn, $"SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'{name}'");

    private static async Task SetThresholdAsync(SqlConnection conn, int seconds, int showAdvanced) =>
        await TempDatabase.ExecAsync(conn, $"""
            EXEC sp_configure 'show advanced options', 1; RECONFIGURE;
            EXEC sp_configure 'blocked process threshold (s)', {seconds}; RECONFIGURE;
            EXEC sp_configure 'show advanced options', {showAdvanced}; RECONFIGURE;
            """);

    private static async Task<SqlConnection> OpenAsync(string connectionString)
    {
        var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        return conn;
    }

    /// <summary>一時の専用 DB を作り、Batch のスキーマ作成（CheckerSchema）でテーブルを用意する。</summary>
    private static async Task<TempDatabase> CreateCheckerDbAsync(string baseConn)
    {
        var db = await TempDatabase.CreateAsync(baseConn);
        await using var conn = await db.OpenAsync();
        await CheckerSchema.EnsureAsync(conn, TestContext.Current.CancellationToken);
        return db;
    }
}
