using System.Globalization;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Web.Server.History;
using ShareSystemChecker.Web.Server.Infrastructure;
using ShareSystemChecker.Web.Server.Monitoring;

namespace ShareSystemChecker.Web.Server.Sessions;

/// <summary>切断の結果。HttpStatus は API の応答コード（Ok=200、拒否=409、KILL 失敗=500）。</summary>
public sealed record KillOutcome(KillCheck Result, string Message, int HttpStatus);

/// <summary>
/// 画面からの切断（KILL）。KILL の直前に同じ接続でセッションを取り直し（SessionQuery と同じ判定）、
/// KillGuard で安全確認してから KILL する。拒否・失敗を含め、すべて chk.OperationLog に記録する。
/// </summary>
public sealed class KillService(SessionQuery sessions, OperationLogStore operationLog, ILogger<KillService> logger)
{
    public async Task<KillOutcome> KillAsync(int spid, KillRequest req, string userName, CancellationToken ct)
    {
        await using var conn = await WebConnection.OpenAsync(sessions.ConnectionString, ct);
        var ownSpid = await GetOwnSpidAsync(conn, ct);

        SessionRow? live;
        KillCheck check;
        try
        {
            live = await sessions.GetAsync(conn, spid, ct);
            check = KillGuard.Check(spid, req, live, ownSpid);
            // 一覧の対象外だが存在するセッション（他 DB のみ使用・本ツール自身の接続など）は NotTargetDb と区別する
            if (check == KillCheck.NotFound && await SessionExistsAsync(conn, spid, ct))
                check = KillCheck.NotTargetDb;
        }
        catch (SqlException ex)
        {
            var msg = SqlPermissionMessage.FromSqlException(ex, SqlPermissionMessage.SessionList)
                ?? $"切断前の確認に失敗しました：{ex.Message}";
            await LogAsync(userName, spid, null, req.Reason, false, $"切断前の確認に失敗：{ex.Message}");
            return new KillOutcome(KillCheck.NotFound, msg, StatusCodes.Status500InternalServerError);
        }

        var message = KillGuard.Message(check, spid, live);
        if (check != KillCheck.Ok)
        {
            var logNote = await LogAsync(userName, spid, live, req.Reason, false, $"{check}：{message}");
            return new KillOutcome(check, message + logNote, StatusCodes.Status409Conflict);
        }

        try
        {
            await using var cmd = conn.CreateCommand();
            // KILL はパラメーター化できないため、int を InvariantCulture で埋め込む（文字列は一切埋め込まない）
            cmd.CommandText = "KILL " + spid.ToString(CultureInfo.InvariantCulture) + ";";
            cmd.CommandTimeout = 30;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException ex)
        {
            var msg = SqlPermissionMessage.FromSqlException(ex, SqlPermissionMessage.Kill)
                ?? $"spid {spid} の切断に失敗しました：{ex.Message}";
            var logNote = await LogAsync(userName, spid, live, req.Reason, false, $"KILL 失敗：{ex.Message}");
            return new KillOutcome(check, msg + logNote, StatusCodes.Status500InternalServerError);
        }

        logger.LogWarning("{User} が spid {Spid}（{Login}@{Host}）を切断しました。", userName, spid, live!.LoginName, live.HostName);
        var note = await LogAsync(userName, spid, live, req.Reason, true, message);
        return new KillOutcome(KillCheck.Ok, message + note, StatusCodes.Status200OK);
    }

    private static async Task<int> GetOwnSpidAsync(SqlConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CAST(@@SPID AS int);";
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<bool> SessionExistsAsync(SqlConnection conn, int spid, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @spid;";
        cmd.Parameters.Add("@spid", System.Data.SqlDbType.Int).Value = spid;
        return (int)(await cmd.ExecuteScalarAsync(ct))! > 0;
    }

    /// <summary>操作ログに記録する。記録に失敗しても切断の結果は変えず、画面向けの注記を返す。</summary>
    /// 要求が中断されても記録は残すため、CancellationToken は使わない。
    private async Task<string> LogAsync(string userName, int spid, SessionRow? live, string? reason, bool succeeded,
        string detail)
    {
        try
        {
            await operationLog.WriteAsync(new OperationLogEntry(userName, "Kill", spid, live?.LoginName, live?.HostName,
                live?.SqlText, reason, succeeded, detail), CancellationToken.None);
            return "";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "操作ログの記録に失敗しました（Kill spid {Spid}）。", spid);
            return $"（注意：操作ログの記録に失敗しました：{ex.Message}）";
        }
    }
}
