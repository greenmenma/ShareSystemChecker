using System.Data;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.Detection;

/// <summary>監視対象 DB を使っている長時間実行中の要求を DMV から探す（軽いポーリング用）。</summary>
public sealed class LongRunningQuery(string monitoredConnectionString)
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(monitoredConnectionString);

    // 監視対象 DB を使っている＝セッション（または要求）の database_id が対象、または対象 DB のロックを持つ（3 部構成名での参照も拾う）
    private const string Sql = """
        DECLARE @dbid int = DB_ID(@db);
        SELECT r.session_id, s.login_name, s.host_name, s.program_name, s.login_time, r.start_time,
               t.text, CAST(r.total_elapsed_time AS bigint) AS elapsed_ms
        FROM sys.dm_exec_requests AS r
        JOIN sys.dm_exec_sessions AS s ON s.session_id = r.session_id
        OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
        WHERE @dbid IS NOT NULL
          AND s.is_user_process = 1
          AND r.session_id <> @@SPID
          AND (s.program_name IS NULL OR s.program_name NOT LIKE N'ShareSystemChecker%')
          AND r.total_elapsed_time >= @minMs
          AND (s.database_id = @dbid
               OR r.database_id = @dbid
               OR EXISTS (SELECT 1 FROM sys.dm_tran_locks AS l
                          WHERE l.request_session_id = r.session_id AND l.resource_database_id = @dbid))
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
