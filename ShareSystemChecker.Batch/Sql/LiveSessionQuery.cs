using System.Data;

namespace ShareSystemChecker.Batch.Sql;

/// <summary>
/// 切断直前の再確認用の、セッションの現在の状態。LoginTime・LastRequestStart はサーバーのローカル時刻。
/// HasWriteActivity：対象 DB でログを使ったトランザクション、または書き込み系ロック（読み取り系 S/IS/Sch-S/RangeS-S 以外）を保持。
/// IsBlockingSchemaModWaiter：Sch-M 待ち（LCK_M_SCH_M）の要求を直接または連鎖で待たせている。
/// </summary>
public sealed record LiveSessionState(int Spid, DateTime LoginTime, DateTime? LastRequestStart,
    bool HasWriteActivity, bool IsBlockingSchemaModWaiter);

/// <summary>指定 spid の現在の状態を DMV から取る。</summary>
public sealed class LiveSessionQuery(string monitoredConnectionString) : AutoKill.ILiveSessionSource
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(monitoredConnectionString);

    // chain：Sch-M 待ちの要求から blocking_session_id を上流へ辿った spid の集まり（循環に備えて深さを制限）
    private const string Sql = """
        DECLARE @dbid int = DB_ID(@db);
        WITH chain AS (
            SELECT r.blocking_session_id AS spid, 1 AS depth
            FROM sys.dm_exec_requests AS r
            WHERE r.wait_type = N'LCK_M_SCH_M' AND r.blocking_session_id > 0
            UNION ALL
            SELECT r.blocking_session_id, c.depth + 1
            FROM chain AS c
            JOIN sys.dm_exec_requests AS r ON r.session_id = c.spid
            WHERE r.blocking_session_id > 0 AND r.blocking_session_id <> c.spid AND c.depth < 50
        )
        SELECT s.session_id, s.login_time, s.last_request_start_time,
            CASE WHEN EXISTS (
                    SELECT 1 FROM sys.dm_tran_session_transactions AS st
                    JOIN sys.dm_tran_database_transactions AS dt ON dt.transaction_id = st.transaction_id
                    WHERE st.session_id = s.session_id AND dt.database_id = @dbid
                      AND dt.database_transaction_log_bytes_used > 0)
                 OR EXISTS (
                    SELECT 1 FROM sys.dm_tran_locks AS l
                    WHERE l.request_session_id = s.session_id AND l.resource_database_id = @dbid
                      AND l.request_status = N'GRANT'
                      AND l.request_mode NOT IN (N'S', N'IS', N'Sch-S', N'RangeS-S', N'NL'))
                 THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS has_write,
            CASE WHEN EXISTS (SELECT 1 FROM chain WHERE chain.spid = s.session_id)
                 THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS blocking_schm
        FROM sys.dm_exec_sessions AS s
        WHERE s.session_id = @spid
          AND s.is_user_process = 1
          AND @dbid IS NOT NULL
          -- 監視対象 DB を使っている（LongRunningQuery と同じ条件）
          AND (s.database_id = @dbid
               OR EXISTS (SELECT 1 FROM sys.dm_exec_requests AS r
                          WHERE r.session_id = s.session_id AND r.database_id = @dbid)
               OR EXISTS (SELECT 1 FROM sys.dm_tran_locks AS l
                          WHERE l.request_session_id = s.session_id AND l.resource_database_id = @dbid))
        OPTION (MAXRECURSION 100);
        """;

    /// <summary>spid が存在しない、または監視対象 DB を使っていなければ null。</summary>
    public async Task<LiveSessionState?> GetAsync(int spid, string databaseName, CancellationToken ct)
    {
        await using var conn = await BatchConnection.OpenAsync(_connectionString, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Sql;
        cmd.CommandTimeout = 30;
        cmd.Parameters.Add("@spid", SqlDbType.Int).Value = spid;
        cmd.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = databaseName;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new LiveSessionState(
            reader.GetInt16(0),
            reader.GetDateTime(1),
            BatchConnection.AsLocal(reader[2]),
            reader.GetBoolean(3),
            reader.GetBoolean(4));
    }
}
