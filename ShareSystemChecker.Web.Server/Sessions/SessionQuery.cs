using System.Data;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Web.Server.Infrastructure;

namespace ShareSystemChecker.Web.Server.Sessions;

/// <summary>
/// 監視対象 DB を使っているユーザーセッションを DMV から取る（一覧と、切断直前の再確認の両方で同じ判定を使う）。
/// 監視対象 DB を使っている＝セッション（または要求）の database_id が対象、または対象 DB のロックを持つ（3 部構成名での参照も拾う）。
/// Batch の LongRunningQuery・LiveSessionQuery と同じ判定。本ツール自身の接続（program_name が ShareSystemChecker で始まる）は除く。
/// </summary>
public sealed class SessionQuery(string monitoredConnectionString, string databaseName)
{
    private readonly string _connectionString = WebConnection.WithApplicationName(monitoredConnectionString);

    public string ConnectionString => _connectionString;

    // 先にユーザーセッションを候補に絞り、dm_tran_locks は候補の spid と対象 DB で 1 回だけ読む（監視負荷を抑える）
    // HasWriteActivity：対象 DB でログを使ったトランザクション、または GRANT 済みの書き込み系ロック（S/IS/Sch-S/RangeS-S/NL 以外）
    // RequestsSchemaMod：LCK_M_SCH_M で待っている、または対象 DB で Sch-M を要求中（未 GRANT）
    private const string Sql = """
        SET NOCOUNT ON;
        DECLARE @dbid int = DB_ID(@db);
        -- 1 つ目の結果セット：監視対象 DB が存在するか
        SELECT CAST(CASE WHEN @dbid IS NULL THEN 0 ELSE 1 END AS bit);
        IF @dbid IS NULL RETURN;

        DECLARE @cand TABLE (session_id smallint NOT NULL PRIMARY KEY, uses_db bit NOT NULL);
        INSERT @cand (session_id, uses_db)
        SELECT s.session_id,
               CASE WHEN s.database_id = @dbid
                         OR EXISTS (SELECT 1 FROM sys.dm_exec_requests AS r
                                    WHERE r.session_id = s.session_id AND r.database_id = @dbid)
                    THEN 1 ELSE 0 END
        FROM sys.dm_exec_sessions AS s
        WHERE s.is_user_process = 1
          AND s.session_id <> @@SPID
          AND (s.program_name IS NULL OR s.program_name NOT LIKE N'ShareSystemChecker%')
          AND (@spid IS NULL OR s.session_id = @spid);

        DECLARE @locks TABLE (session_id int NOT NULL PRIMARY KEY, has_write bit NOT NULL, wants_schm bit NOT NULL);
        INSERT @locks (session_id, has_write, wants_schm)
        SELECT l.request_session_id,
               MAX(CASE WHEN l.request_status = N'GRANT'
                         AND l.request_mode NOT IN (N'S', N'IS', N'Sch-S', N'RangeS-S', N'NL') THEN 1 ELSE 0 END),
               MAX(CASE WHEN l.request_status <> N'GRANT' AND l.request_mode = N'Sch-M' THEN 1 ELSE 0 END)
        FROM sys.dm_tran_locks AS l
        WHERE l.resource_database_id = @dbid
          AND l.request_session_id IN (SELECT session_id FROM @cand)
        GROUP BY l.request_session_id;

        DECLARE @logw TABLE (session_id int NOT NULL PRIMARY KEY);
        INSERT @logw (session_id)
        SELECT DISTINCT st.session_id
        FROM sys.dm_tran_session_transactions AS st
        JOIN sys.dm_tran_database_transactions AS dt ON dt.transaction_id = st.transaction_id
        WHERE dt.database_id = @dbid
          AND dt.database_transaction_log_bytes_used > 0
          AND st.session_id IN (SELECT session_id FROM @cand);

        SELECT s.session_id, s.login_name, s.host_name, s.program_name, s.login_time,
               COALESCE(r.status, s.status) AS status, r.start_time,
               CAST(r.total_elapsed_time AS bigint) AS elapsed_ms,
               r.wait_type, r.wait_resource, NULLIF(r.blocking_session_id, 0) AS blocking_spid,
               s.open_transaction_count,
               DB_NAME(COALESCE(r.database_id, s.database_id)) AS current_db,
               CAST(CASE WHEN k.has_write = 1 OR w.session_id IS NOT NULL THEN 1 ELSE 0 END AS bit) AS has_write,
               CAST(CASE WHEN r.wait_type = N'LCK_M_SCH_M' OR k.wants_schm = 1 THEN 1 ELSE 0 END AS bit) AS wants_schm,
               t.text
        FROM @cand AS c
        JOIN sys.dm_exec_sessions AS s ON s.session_id = c.session_id
        LEFT JOIN @locks AS k ON k.session_id = c.session_id
        LEFT JOIN @logw AS w ON w.session_id = c.session_id
        OUTER APPLY (SELECT TOP (1) rr.status, rr.start_time, rr.total_elapsed_time, rr.wait_type, rr.wait_resource,
                            rr.blocking_session_id, rr.database_id, rr.sql_handle
                     FROM sys.dm_exec_requests AS rr
                     WHERE rr.session_id = s.session_id
                     ORDER BY rr.request_id) AS r
        OUTER APPLY (SELECT TOP (1) cn.most_recent_sql_handle
                     FROM sys.dm_exec_connections AS cn
                     WHERE cn.session_id = s.session_id
                     ORDER BY cn.connect_time) AS cn
        OUTER APPLY sys.dm_exec_sql_text(COALESCE(r.sql_handle, cn.most_recent_sql_handle)) AS t
        WHERE c.uses_db = 1 OR k.session_id IS NOT NULL
        ORDER BY s.session_id;
        """;

    /// <summary>監視対象 DB を使っているユーザーセッションの一覧（Annotate 前）。</summary>
    public async Task<IReadOnlyList<SessionRow>> ListAsync(CancellationToken ct)
    {
        TargetDbNotFoundException.ThrowIfEmpty(databaseName);
        await using var conn = await WebConnection.OpenAsync(_connectionString, ct);
        return await QueryAsync(conn, null, ct);
    }

    /// <summary>指定 spid の現在の行。監視対象 DB を使うユーザーセッションでなければ null。conn の @@SPID 自身は返さない。</summary>
    public async Task<SessionRow?> GetAsync(SqlConnection conn, int spid, CancellationToken ct) =>
        (await QueryAsync(conn, spid, ct)).FirstOrDefault(r => r.Spid == spid);

    /// <summary>監視対象 DB が未設定・存在しなければ TargetDbNotFoundException。</summary>
    private async Task<IReadOnlyList<SessionRow>> QueryAsync(SqlConnection conn, int? spid, CancellationToken ct)
    {
        TargetDbNotFoundException.ThrowIfEmpty(databaseName);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Sql;
        cmd.CommandTimeout = 30;
        cmd.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = databaseName;
        cmd.Parameters.Add("@spid", SqlDbType.Int).Value = (object?)spid ?? DBNull.Value;

        var list = new List<SessionRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || !reader.GetBoolean(0)) throw new TargetDbNotFoundException(databaseName);
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new SessionRow(
                Convert.ToInt32(reader[0]),
                WebConnection.AsString(reader[1]),
                WebConnection.AsString(reader[2]),
                WebConnection.AsString(reader[3]),
                reader.GetDateTime(4),
                WebConnection.AsString(reader[5]) ?? "",
                WebConnection.AsLocal(reader[6]),
                reader.IsDBNull(7) ? null : reader.GetInt64(7),
                WebConnection.AsString(reader[8]),
                WebConnection.AsString(reader[9]),
                reader.IsDBNull(10) ? null : Convert.ToInt32(reader[10]),
                Convert.ToInt32(reader[11]),
                WebConnection.AsString(reader[12]),
                reader.GetBoolean(13),
                reader.GetBoolean(14),
                WebConnection.AsString(reader[15])?.Trim()));
        }
        return list;
    }
}
