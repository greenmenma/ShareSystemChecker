using Microsoft.Data.SqlClient;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

/// <summary>統合テスト用の一時 DB・拡張イベントセッション・ブロッキング発生の補助。</summary>
internal sealed class TempDatabase : IAsyncDisposable
{
    public string BaseConnectionString { get; }
    public string Name { get; }
    public string ConnectionString { get; }

    private TempDatabase(string baseConn, string name)
    {
        BaseConnectionString = baseConn;
        Name = name;
        ConnectionString = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = name }.ConnectionString;
    }

    /// <summary>SSC_TEST_SQL が無ければテストをスキップする。</summary>
    public static string RequireBaseConnectionString()
    {
        var baseConn = Environment.GetEnvironmentVariable("SSC_TEST_SQL");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConn), "SSC_TEST_SQL が未設定のためスキップ");
        return baseConn!;
    }

    /// <summary>一時 DB を作り、テーブル dbo.T（10 行）を用意する。</summary>
    public static async Task<TempDatabase> CreateAsync(string baseConn)
    {
        var name = "ssc_test_" + Guid.NewGuid().ToString("N");
        await using (var master = new SqlConnection(baseConn))
        {
            await master.OpenAsync();
            await ExecAsync(master, $"CREATE DATABASE [{name}]");
        }
        var db = new TempDatabase(baseConn, name);
        await using var conn = await db.OpenAsync();
        await ExecAsync(conn, """
            CREATE TABLE dbo.T (Id int NOT NULL PRIMARY KEY, Val nvarchar(50) NULL);
            INSERT dbo.T (Id, Val) SELECT v, N'x' FROM (VALUES (1),(2),(3),(4),(5),(6),(7),(8),(9),(10)) AS a(v);
            """);
        return db;
    }

    public async Task<SqlConnection> OpenAsync(string? appName = null)
    {
        var b = new SqlConnectionStringBuilder(ConnectionString) { Pooling = false };
        if (appName != null) b.ApplicationName = appName;
        var conn = new SqlConnection(b.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async Task<SqlConnection> OpenMasterAsync(string? appName = null)
    {
        var b = new SqlConnectionStringBuilder(BaseConnectionString) { Pooling = false, InitialCatalog = "master" };
        if (appName != null) b.ApplicationName = appName;
        var conn = new SqlConnection(b.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(BaseConnectionString);
        await master.OpenAsync();
        await ExecAsync(master, $"IF DB_ID(N'{Name}') IS NOT NULL BEGIN ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]; END");
    }

    public static async Task ExecAsync(SqlConnection conn, string sql, int timeoutSeconds = 30)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = timeoutSeconds;
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (T)(await cmd.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// blocked_process_report を集めるテスト用拡張イベントセッション。
/// 作成時に blocked process threshold を 5 秒にし、破棄時にセッション削除と設定の復元を行う。
/// </summary>
internal sealed class TempXeSession : IAsyncDisposable
{
    private readonly string _baseConn;
    private readonly int _origShowAdvanced;
    private readonly int _origThreshold;

    public string Name { get; }
    /// <summary>event_file の絶対パス（拡張子 .xel 付き）。</summary>
    public string FilePath { get; }
    public string Folder { get; }
    public char Separator { get; }

    private TempXeSession(string baseConn, string name, string folder, char sep, int origShowAdvanced, int origThreshold)
    {
        _baseConn = baseConn;
        Name = name;
        Folder = folder;
        Separator = sep;
        FilePath = folder + sep + name + ".xel";
        _origShowAdvanced = origShowAdvanced;
        _origThreshold = origThreshold;
    }

    public static async Task<TempXeSession> CreateAsync(string baseConn, string databaseName)
    {
        await using var conn = new SqlConnection(baseConn);
        await conn.OpenAsync();

        // ログフォルダは SERVERPROPERTY('ErrorLogFileName') から求め、区切り文字もそれに合わせる
        var errorLog = await TempDatabase.ScalarAsync<string>(conn, "SELECT CAST(SERVERPROPERTY('ErrorLogFileName') AS nvarchar(400))");
        var sep = errorLog.Contains('\\') ? '\\' : '/';
        var folder = errorLog[..errorLog.LastIndexOf(sep)];

        var origShowAdvanced = await TempDatabase.ScalarAsync<int>(conn,
            "SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'show advanced options'");
        var origThreshold = await TempDatabase.ScalarAsync<int>(conn,
            "SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'blocked process threshold (s)'");

        var name = "ssc_test_xe_" + Guid.NewGuid().ToString("N")[..12];
        var session = new TempXeSession(baseConn, name, folder, sep, origShowAdvanced, origThreshold);
        try
        {
            await TempDatabase.ExecAsync(conn, """
                EXEC sp_configure 'show advanced options', 1; RECONFIGURE;
                EXEC sp_configure 'blocked process threshold (s)', 5; RECONFIGURE;
                """);
            var dbId = await TempDatabase.ScalarAsync<int>(conn, $"SELECT CAST(DB_ID(N'{databaseName}') AS int)");
            await TempDatabase.ExecAsync(conn, $"""
                CREATE EVENT SESSION [{name}] ON SERVER
                ADD EVENT sqlserver.blocked_process_report (WHERE ([database_id] = {dbId}))
                ADD TARGET package0.event_file (SET filename = N'{session.FilePath}', max_file_size = (5), max_rollover_files = (4))
                WITH (MAX_DISPATCH_LATENCY = 1 SECONDS, EVENT_RETENTION_MODE = ALLOW_SINGLE_EVENT_LOSS, STARTUP_STATE = OFF);
                ALTER EVENT SESSION [{name}] ON SERVER STATE = START;
                """);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
        return session;
    }

    public async ValueTask DisposeAsync()
    {
        await using var conn = new SqlConnection(_baseConn);
        await conn.OpenAsync();
        await TempDatabase.ExecAsync(conn, $"""
            IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'{Name}') DROP EVENT SESSION [{Name}] ON SERVER;
            EXEC sp_configure 'show advanced options', 1; RECONFIGURE;
            EXEC sp_configure 'blocked process threshold (s)', {_origThreshold}; RECONFIGURE;
            EXEC sp_configure 'show advanced options', {_origShowAdvanced}; RECONFIGURE;
            """);
    }
}

/// <summary>接続 A が S ロック（HOLDLOCK, TABLOCK）を保持し、接続 B の ALTER TABLE を Sch-M 待ちにさせる。</summary>
internal sealed class SchemaModBlocking : IAsyncDisposable
{
    private readonly SqlConnection _holder;
    private readonly SqlConnection _waiter;
    private readonly Task _waiterTask;

    public int HolderSpid { get; }
    public int WaiterSpid { get; }

    private SchemaModBlocking(SqlConnection holder, SqlConnection waiter, Task waiterTask, int holderSpid, int waiterSpid)
    {
        _holder = holder;
        _waiter = waiter;
        _waiterTask = waiterTask;
        HolderSpid = holderSpid;
        WaiterSpid = waiterSpid;
    }

    public static async Task<SchemaModBlocking> StartAsync(TempDatabase db, SqlConnection? holder = null)
    {
        holder ??= await db.OpenAsync("ssc-test-holder");
        var holderSpid = await TempDatabase.ScalarAsync<short>(holder, "SELECT @@SPID");
        await TempDatabase.ExecAsync(holder, "BEGIN TRAN; SELECT COUNT(*) FROM dbo.T WITH (HOLDLOCK, TABLOCK);");

        var waiter = await db.OpenAsync("ssc-test-waiter");
        var waiterSpid = await TempDatabase.ScalarAsync<short>(waiter, "SELECT @@SPID");
        // 待たされる側：失敗（タイムアウト・キャンセル）は無視する
        var task = Task.Run(async () =>
        {
            try { await TempDatabase.ExecAsync(waiter, "ALTER TABLE dbo.T ADD Extra int NULL;", 120); }
            catch (SqlException) { }
            catch (InvalidOperationException) { }
        });
        return new SchemaModBlocking(holder, waiter, task, holderSpid, waiterSpid);
    }

    /// <summary>ブロック元のトランザクションを終わらせ、待たされた側の完了を待つ。</summary>
    public async Task ReleaseAsync()
    {
        if (_holder.State == System.Data.ConnectionState.Open)
            await TempDatabase.ExecAsync(_holder, "IF @@TRANCOUNT > 0 ROLLBACK;");
        await Task.WhenAny(_waiterTask, Task.Delay(TimeSpan.FromSeconds(30)));
    }

    public async ValueTask DisposeAsync()
    {
        try { await ReleaseAsync(); } catch { /* 片付けの失敗は無視 */ }
        await _holder.DisposeAsync();
        await _waiter.DisposeAsync();
    }
}
