using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Web.Server.History;
using ShareSystemChecker.Web.Server.Infrastructure;

namespace ShareSystemChecker.Web.Server.Monitoring;

/// <summary>監視の状態（画面の監視設定・ダッシュボード）。EnabledAtUtc・EnabledBy・XeFilePath は chk.MonitorSetting の値。</summary>
public sealed record MonitorStatus(int? ThresholdSeconds, bool SessionExists, bool SessionRunning, string? XeFilePath,
    DateTime? EnabledAtUtc, string? EnabledBy)
{
    /// <summary>画面向けの注記（有効化・無効化は成功したが操作ログの記録に失敗した場合など）。通常は null。</summary>
    public string? Message { get; init; }
}

/// <summary>
/// ［監視を有効化］［監視を無効化］（設計書 8.5）。何度押しても同じ結果になるようにする。
/// 有効化：元の blocked process threshold を chk.MonitorSetting に記録 → show advanced options を一時的に 1 にして閾値を設定
/// → 元に戻す → 拡張イベントのセッションを作成（既にあれば作り直さない）・開始。
/// 無効化：セッションを停止・削除し、閾値を記録しておいた元の値に戻す（.xel ファイルと XeReadState は残す）。
/// </summary>
public sealed class MonitorSetupService(string monitoredConnectionString, string checkerConnectionString,
    string databaseName, int thresholdSeconds, ILogger<MonitorSetupService>? logger = null)
{
    // 有効化・無効化を同時に実行すると、元の閾値の記録や show advanced options の戻しが入り混じるため排他にする
    // （このクラスはシングルトンで登録する）
    private readonly SemaphoreSlim _gate = new(1, 1);

    public const string SessionName = "ShareSystemChecker_Blocking";
    public const string XeFileName = SessionName + ".xel";

    private readonly string _serverConnectionString = WebConnection.WithApplicationName(monitoredConnectionString);
    private readonly string _checkerConnectionString = WebConnection.WithApplicationName(checkerConnectionString);
    private readonly OperationLogStore _operationLog = new(checkerConnectionString);

    private sealed record ServerState(int? Threshold, int ShowAdvanced, string? ErrorLogFileName, int? DatabaseId,
        bool SessionExists, bool SessionRunning, string? SessionFilePath);

    private sealed record SettingRow(int? OriginalThresholdSeconds, string XeFilePath, int DatabaseId, DateTime EnabledAtUtc,
        string EnabledBy);

    public async Task<MonitorStatus> GetStatusAsync(CancellationToken ct)
    {
        ServerState state;
        try
        {
            await using var conn = await WebConnection.OpenAsync(_serverConnectionString, ct);
            state = await ReadServerStateAsync(conn, ct);
        }
        catch (SqlException ex)
        {
            throw new UserFacingException(SqlPermissionMessage.FromSqlException(ex, SqlPermissionMessage.SessionList)
                ?? $"監視の状態の取得に失敗しました：{ex.Message}", ex);
        }
        var row = await ReadSettingAsync(ct);
        return new MonitorStatus(state.Threshold, state.SessionExists, state.SessionRunning, row?.XeFilePath,
            row?.EnabledAtUtc, row?.EnabledBy);
    }

    public async Task<MonitorStatus> EnableAsync(string userName, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var details = await EnableCoreAsync(userName, ct);
            var note = await TryLogAsync(userName, "Enable", true, string.Join("／", details));
            return await GetStatusAsync(CancellationToken.None) with { Message = note };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MonitorStatus> DisableAsync(string userName, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var details = await DisableCoreAsync(userName, ct);
            var note = await TryLogAsync(userName, "Disable", true, string.Join("／", details));
            return await GetStatusAsync(CancellationToken.None) with { Message = note };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<string>> EnableCoreAsync(string userName, CancellationToken ct)
    {
        var operation = SqlPermissionMessage.SessionList;
        var details = new List<string>();
        try
        {
            TargetDbNotFoundException.ThrowIfEmpty(databaseName);
            await using var conn = await WebConnection.OpenAsync(_serverConnectionString, ct);
            var state = await ReadServerStateAsync(conn, ct);
            if (state.DatabaseId is not { } dbId) throw new TargetDbNotFoundException(databaseName);

            // 既存のセッションがあればそのファイルを使う（作り直さないので、Batch が読むパスと一致させる）
            var xePath = state.SessionFilePath ?? BuildXeFilePath(state.ErrorLogFileName);

            // 元の閾値：記録済み（有効化中または前回の有効化が途中で失敗）ならそのまま、未記録なら現在値を記録する
            // （再有効化で自分が設定した値を「元の値」として上書きしない。無効化で戻したら NULL に戻す）
            // サーバーの設定を変える前に専用 DB を読み書きする（テーブルがなければ何も変えずに 503）
            var row = await ReadSettingAsync(ct);
            var original = row?.OriginalThresholdSeconds ?? state.Threshold;
            await UpsertSettingAsync(original, xePath, dbId, userName, ct);
            details.Add($"database_id={dbId}、ファイル={xePath}、元の閾値={Describe(original)}");

            // ここから先はサーバーの設定を変えるため、途中で中断しない
            if (state.Threshold != thresholdSeconds)
            {
                operation = SqlPermissionMessage.ThresholdChange;
                await SetThresholdAsync(conn, thresholdSeconds, state.ShowAdvanced);
                details.Add($"blocked process threshold を {Describe(state.Threshold)} → {thresholdSeconds} 秒に変更");
            }

            operation = SqlPermissionMessage.EventSession;
            if (!state.SessionExists)
            {
                await ExecAsync(conn, BuildCreateSessionSql(dbId, xePath));
                details.Add("拡張イベントのセッションを作成");
            }
            if (!state.SessionRunning)
            {
                await ExecAsync(conn, $"""
                    IF NOT EXISTS (SELECT 1 FROM sys.dm_xe_sessions WHERE name = N'{SessionName}')
                        ALTER EVENT SESSION [{SessionName}] ON SERVER STATE = START;
                    """);
                details.Add("拡張イベントのセッションを開始");
            }
            if (state.SessionExists && state.SessionRunning && state.Threshold == thresholdSeconds)
                details.Add("既に有効のため変更なし");
            return details;
        }
        catch (SqlException ex)
        {
            var message = SqlPermissionMessage.FromSqlException(ex, operation)
                ?? $"監視の有効化に失敗しました（{operation}）：{ex.Message}";
            await TryLogAsync(userName, "Enable", false, string.Join("／", details.Append(message)));
            throw new UserFacingException(message, ex);
        }
        catch (Exception ex) when (ex is UserFacingException or TargetDbNotFoundException)
        {
            await TryLogAsync(userName, "Enable", false, string.Join("／", details.Append(ex.Message)));
            throw;
        }
    }

    private async Task<List<string>> DisableCoreAsync(string userName, CancellationToken ct)
    {
        var operation = SqlPermissionMessage.SessionList;
        var details = new List<string>();
        try
        {
            // セッションを止める前に専用 DB を読む（テーブルがなければ何も変えずに 503）
            var row = await ReadSettingAsync(ct);

            await using var conn = await WebConnection.OpenAsync(_serverConnectionString, ct);
            var state = await ReadServerStateAsync(conn, ct);

            // ここから先はサーバーの設定を変えるため、途中で中断しない
            operation = SqlPermissionMessage.EventSession;
            if (state.SessionExists)
            {
                await ExecAsync(conn, $"""
                    IF EXISTS (SELECT 1 FROM sys.dm_xe_sessions WHERE name = N'{SessionName}')
                        ALTER EVENT SESSION [{SessionName}] ON SERVER STATE = STOP;
                    IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'{SessionName}')
                        DROP EVENT SESSION [{SessionName}] ON SERVER;
                    """);
                details.Add("拡張イベントのセッションを停止・削除");
            }

            if (row?.OriginalThresholdSeconds is { } original)
            {
                if (state.Threshold != original)
                {
                    operation = SqlPermissionMessage.ThresholdChange;
                    await SetThresholdAsync(conn, original, state.ShowAdvanced);
                    details.Add($"blocked process threshold を {Describe(state.Threshold)} → {original} 秒に戻す");
                }
                // 元の値は戻したので記録を消す（行と XeFilePath は Batch の読み残しのため残す）
                await ClearOriginalAsync();
            }
            else
            {
                details.Add("元の閾値の記録がないため blocked process threshold は変更しない");
            }
            if (!state.SessionExists && row?.OriginalThresholdSeconds is null) details.Add("既に無効のため変更なし");
            return details;
        }
        catch (SqlException ex)
        {
            var message = SqlPermissionMessage.FromSqlException(ex, operation)
                ?? $"監視の無効化に失敗しました（{operation}）：{ex.Message}";
            await TryLogAsync(userName, "Disable", false, string.Join("／", details.Append(message)));
            throw new UserFacingException(message, ex);
        }
    }

    /// <summary>拡張イベントのファイルの絶対パス＝エラーログのフォルダ＋ファイル名（区切り文字はエラーログのパスに合わせる）。</summary>
    internal static string BuildXeFilePath(string? errorLogFileName)
    {
        if (string.IsNullOrWhiteSpace(errorLogFileName))
            throw new UserFacingException("SQL Server のエラーログのパス（SERVERPROPERTY('ErrorLogFileName')）が取得できないため、拡張イベントのファイルの場所を決められません。");
        var sep = errorLogFileName.Contains('\\') ? '\\' : '/';
        var index = errorLogFileName.LastIndexOf(sep);
        if (index <= 0)
            throw new UserFacingException($"SQL Server のエラーログのパス「{errorLogFileName}」からフォルダを求められません。");
        return errorLogFileName[..index] + sep + XeFileName;
    }

    /// <summary>
    /// 拡張イベントのセッション作成の DDL（DDL はパラメーターを使えないため、database_id は整数、
    /// パスは単一引用符を 2 つに重ねてエスケープして埋め込む。セッション名は定数）。
    /// </summary>
    internal static string BuildCreateSessionSql(int databaseId, string xeFilePath) => $"""
        IF NOT EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'{SessionName}')
        CREATE EVENT SESSION [{SessionName}] ON SERVER
        ADD EVENT sqlserver.blocked_process_report (
            WHERE ([database_id] = {databaseId.ToString(CultureInfo.InvariantCulture)}))
        ADD TARGET package0.event_file (
            SET filename = N'{xeFilePath.Replace("'", "''")}',
                max_file_size = (5),
                max_rollover_files = (4))
        WITH (MAX_DISPATCH_LATENCY = 5 SECONDS,
              EVENT_RETENTION_MODE = ALLOW_SINGLE_EVENT_LOSS,
              STARTUP_STATE = ON);
        """;

    private static string Describe(int? seconds) => seconds?.ToString(CultureInfo.InvariantCulture) ?? "不明";

    private async Task<ServerState> ReadServerStateAsync(SqlConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'blocked process threshold (s)'),
                (SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'show advanced options'),
                CAST(SERVERPROPERTY('ErrorLogFileName') AS nvarchar(400)),
                DB_ID(@db),
                CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = @name) THEN 1 ELSE 0 END AS bit),
                CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.dm_xe_sessions WHERE name = @name) THEN 1 ELSE 0 END AS bit),
                (SELECT TOP (1) CAST(f.value AS nvarchar(400))
                 FROM sys.server_event_session_fields AS f
                 JOIN sys.server_event_sessions AS s ON s.event_session_id = f.event_session_id
                 WHERE s.name = @name AND f.name = N'filename');
            """;
        cmd.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = databaseName;
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = SessionName;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new ServerState(
            reader.IsDBNull(0) ? null : Convert.ToInt32(reader[0], CultureInfo.InvariantCulture),
            reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader[1], CultureInfo.InvariantCulture),
            WebConnection.AsString(reader[2]),
            // DB_ID は smallint で返るため Convert で受ける
            reader.IsDBNull(3) ? null : Convert.ToInt32(reader[3], CultureInfo.InvariantCulture),
            reader.GetBoolean(4),
            reader.GetBoolean(5),
            WebConnection.AsString(reader[6]));
    }

    /// <summary>
    /// show advanced options を一時的に 1 にして閾値を設定し、元の値に戻す。
    /// 戻しに失敗しても元の例外（閾値の設定の失敗）を隠さないよう、戻しの失敗はログに出すだけにする。
    /// </summary>
    private async Task SetThresholdAsync(SqlConnection conn, int seconds, int originalShowAdvanced)
    {
        if (originalShowAdvanced != 1)
            await ExecAsync(conn, "EXEC sp_configure N'show advanced options', 1; RECONFIGURE;");
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "EXEC sp_configure N'blocked process threshold (s)', @v; RECONFIGURE;";
            cmd.Parameters.Add("@v", SqlDbType.Int).Value = seconds;
            await cmd.ExecuteNonQueryAsync(CancellationToken.None);
        }
        finally
        {
            if (originalShowAdvanced != 1)
            {
                try
                {
                    await using var restore = conn.CreateCommand();
                    restore.CommandText = "EXEC sp_configure N'show advanced options', @v; RECONFIGURE;";
                    restore.Parameters.Add("@v", SqlDbType.Int).Value = originalShowAdvanced;
                    await restore.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "show advanced options を元の値（{Value}）に戻せませんでした。手動で戻してください。", originalShowAdvanced);
                }
            }
        }
    }

    /// <summary>サーバーの設定を変える SQL。途中で中断しないよう CancellationToken は使わない。</summary>
    private static async Task ExecAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 60;
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<SettingRow?> ReadSettingAsync(CancellationToken ct)
    {
        try
        {
            await using var conn = await WebConnection.OpenAsync(_checkerConnectionString, ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT OriginalThresholdSeconds, XeFilePath, DatabaseId, EnabledAtUtc, EnabledBy FROM chk.MonitorSetting WHERE Id = 1;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            return new SettingRow(
                reader.IsDBNull(0) ? null : reader.GetInt32(0),
                reader.GetString(1),
                reader.GetInt32(2),
                DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
                reader.GetString(4));
        }
        catch (SqlException ex) when (ex.Number == CheckerNotReadyException.InvalidObjectName)
        {
            throw new CheckerNotReadyException(ex);
        }
    }

    private async Task UpsertSettingAsync(int? original, string xeFilePath, int databaseId, string userName, CancellationToken ct)
    {
        try
        {
            await using var conn = await WebConnection.OpenAsync(_checkerConnectionString, ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SET XACT_ABORT ON;
                BEGIN TRAN;
                UPDATE chk.MonitorSetting WITH (UPDLOCK, HOLDLOCK)
                SET OriginalThresholdSeconds = @Original, XeFilePath = @Path, DatabaseId = @DbId,
                    EnabledAtUtc = SYSUTCDATETIME(), EnabledBy = @User
                WHERE Id = 1;
                IF @@ROWCOUNT = 0
                    INSERT chk.MonitorSetting (Id, OriginalThresholdSeconds, XeFilePath, DatabaseId, EnabledAtUtc, EnabledBy)
                    VALUES (1, @Original, @Path, @DbId, SYSUTCDATETIME(), @User);
                COMMIT;
                """;
            cmd.Parameters.Add("@Original", SqlDbType.Int).Value = WebConnection.Db(original);
            cmd.Parameters.Add("@Path", SqlDbType.NVarChar, 400).Value = xeFilePath;
            cmd.Parameters.Add("@DbId", SqlDbType.Int).Value = databaseId;
            cmd.Parameters.Add("@User", SqlDbType.NVarChar, 256).Value = userName.Length <= 256 ? userName : userName[..256];
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException ex) when (ex.Number == CheckerNotReadyException.InvalidObjectName)
        {
            throw new CheckerNotReadyException(ex);
        }
    }

    private async Task ClearOriginalAsync()
    {
        await using var conn = await WebConnection.OpenAsync(_checkerConnectionString, CancellationToken.None);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE chk.MonitorSetting SET OriginalThresholdSeconds = NULL WHERE Id = 1;";
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>
    /// 操作ログに記録する。記録に失敗しても有効化・無効化の結果は変えず（失敗時は元のエラーを優先）、画面向けの注記を返す。
    /// 要求が中断されても記録は残すため、CancellationToken は使わない。
    /// </summary>
    private async Task<string?> TryLogAsync(string userName, string action, bool succeeded, string detail)
    {
        try
        {
            await _operationLog.WriteAsync(new OperationLogEntry(userName, action, null, null, null, null, null, succeeded, detail),
                CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "操作ログの記録に失敗しました（{Action}）。", action);
            return $"注意：操作ログの記録に失敗しました：{ex.Message}";
        }
    }
}
