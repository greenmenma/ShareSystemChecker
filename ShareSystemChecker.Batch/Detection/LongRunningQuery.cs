using System.Data;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.Detection;

/// <summary>監視対象 DB を使っている長時間実行中の要求を DMV から探す（軽いポーリング用）。</summary>
public sealed class LongRunningQuery(string monitoredConnectionString)
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(monitoredConnectionString);

    // 監視対象 DB を使っている＝セッション（または要求）の database_id が対象、または対象 DB のロックを持つ（3 部構成名での参照も拾う）
    // 先に経過時間・アプリ名・ユーザープロセス・自分自身で候補を絞り、dm_tran_locks は候補の spid と対象 DB で 1 回だけ読む（監視負荷を抑える）
    private const string Sql = """
        SET NOCOUNT ON;
        DECLARE @dbid int = DB_ID(@db);
        IF @dbid IS NULL RETURN;

        DECLARE @cand TABLE (session_id smallint NOT NULL PRIMARY KEY, uses_db bit NOT NULL);
        INSERT @cand (session_id, uses_db)
        SELECT r.session_id,
               MAX(CASE WHEN s.database_id = @dbid OR r.database_id = @dbid THEN 1 ELSE 0 END)
        FROM sys.dm_exec_requests AS r
        JOIN sys.dm_exec_sessions AS s ON s.session_id = r.session_id
        WHERE s.is_user_process = 1
          AND r.session_id <> @@SPID
          AND (s.program_name IS NULL OR s.program_name NOT LIKE N'ShareSystemChecker%')
          AND r.total_elapsed_time >= @minMs
        GROUP BY r.session_id;

        -- 3 部構成名で参照しているセッション：対象 DB のロックを持つ候補（dm_tran_locks は 1 回だけ読む）
        IF EXISTS (SELECT 1 FROM @cand WHERE uses_db = 0)
        BEGIN
            DECLARE @lockers TABLE (session_id int NOT NULL PRIMARY KEY);
            INSERT @lockers (session_id)
            SELECT DISTINCT l.request_session_id
            FROM sys.dm_tran_locks AS l
            WHERE l.resource_database_id = @dbid
              AND l.request_session_id IN (SELECT session_id FROM @cand WHERE uses_db = 0);

            UPDATE c SET uses_db = 1
            FROM @cand AS c
            JOIN @lockers AS k ON k.session_id = c.session_id;
        END;

        SELECT r.session_id, s.login_name, s.host_name, s.program_name, s.login_time, r.start_time,
               t.text, CAST(r.total_elapsed_time AS bigint) AS elapsed_ms
        FROM @cand AS c
        JOIN sys.dm_exec_requests AS r ON r.session_id = c.session_id
        JOIN sys.dm_exec_sessions AS s ON s.session_id = r.session_id
        OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
        WHERE c.uses_db = 1
          AND r.total_elapsed_time >= @minMs
        ORDER BY r.total_elapsed_time DESC;
        """;

    /// <summary>minMinutes 分以上実行中の要求を返す。時刻（LoginTime・RequestStart）はサーバーのローカル時刻。</summary>
    public async Task<IReadOnlyList<(SessionSnapshot Session, long ElapsedMs)>> FindAsync(string databaseName,
        int minMinutes, CancellationToken ct)
    {
        await using var conn = await BatchConnection.OpenAsync(_connectionString, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = Sql;
        cmd.CommandTimeout = 30;
        cmd.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = databaseName;
        cmd.Parameters.Add("@minMs", SqlDbType.BigInt).Value = (long)minMinutes * 60_000;

        var list = new List<(SessionSnapshot, long)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var session = new SessionSnapshot(
                reader.GetInt16(0),
                BatchConnection.AsString(reader[1]),
                BatchConnection.AsString(reader[2]),
                BatchConnection.AsString(reader[3]),
                BatchConnection.AsLocal(reader[4]),
                BatchConnection.AsLocal(reader[5]),
                BatchConnection.AsString(reader[6])?.Trim());
            list.Add((session, reader.GetInt64(7)));
        }
        return list;
    }
}
