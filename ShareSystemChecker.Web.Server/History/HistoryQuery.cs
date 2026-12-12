using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Web.Server.Infrastructure;

namespace ShareSystemChecker.Web.Server.History;

/// <summary>インシデントの種別（chk.Incident.Kind。Batch の IncidentKind と同じ値）。</summary>
public enum IncidentKind : byte { LongRunning = 0, Blocking = 1, UpdateBlocked = 2 }

/// <summary>Batch のハートビート（chk.BatchStatus）。Alive は 2 分以内にハートビートがあるか。</summary>
public sealed record BatchStatusDto(DateTime HeartbeatAtUtc, string? HostName, string? Version, JsonElement? Settings, bool Alive);

public sealed record IncidentDto(long Id, IncidentKind Kind, string IncidentKey, DateTime StartedAtUtc, DateTime LastSeenAtUtc,
    DateTime? EndedAtUtc, long MaxDurationMs, int MaxBlockedCount, int Spid, string? LoginName, string? HostName,
    string? ProgramName, DateTime? LoginTime, DateTime? RequestStart, string? SqlText, string? BlockedSqlText,
    DateTime? LastNotifiedAtUtc, int NotifyCount);

public sealed record BlockingEventDto(long Id, DateTime EventTimeUtc, DateTime ReceivedAtUtc, long? MonitorLoop,
    int? BlockedSpid, int? BlockingSpid, string EventXml);

public sealed record MailLogDto(long Id, DateTime AtUtc, string ToAddresses, string Subject, bool Succeeded, string? Error);

public sealed record IncidentDetailDto(IncidentDto Incident, IReadOnlyList<BlockingEventDto> Events, IReadOnlyList<MailLogDto> Mails);

public sealed record OperationLogDto(long Id, DateTime AtUtc, string UserName, string Action, int? Spid, string? TargetLogin,
    string? TargetHost, string? TargetSql, string? Reason, bool Succeeded, string? Detail);

/// <summary>専用 DB（chk）の読み取り：Batch の状態・インシデント・操作ログ。件数は新しい順に上限まで。</summary>
public sealed class HistoryQuery(string checkerConnectionString)
{
    /// <summary>一覧で返す最大件数（ページングはしない）。</summary>
    public const int MaxRows = 500;

    /// <summary>ハートビートが途絶えたとみなす時間。</summary>
    public static readonly TimeSpan BatchAliveWindow = TimeSpan.FromMinutes(2);

    private readonly string _connectionString = WebConnection.WithApplicationName(checkerConnectionString);

    private const string IncidentColumns = """
        Id, Kind, IncidentKey, StartedAtUtc, LastSeenAtUtc, EndedAtUtc, MaxDurationMs, MaxBlockedCount, Spid,
        LoginName, HostName, ProgramName, LoginTime, RequestStart, SqlText, BlockedSqlText, LastNotifiedAtUtc, NotifyCount
        """;

    public async Task<BatchStatusDto?> GetBatchStatusAsync(CancellationToken ct) =>
        await RunAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT HeartbeatAtUtc, HostName, Version, SettingsJson,
                       CAST(CASE WHEN HeartbeatAtUtc >= DATEADD(SECOND, -@window, SYSUTCDATETIME()) THEN 1 ELSE 0 END AS bit)
                FROM chk.BatchStatus WHERE Id = 1;
                """;
            cmd.Parameters.Add("@window", SqlDbType.Int).Value = (int)BatchAliveWindow.TotalSeconds;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            return new BatchStatusDto(
                WebConnection.AsUtc(reader[0])!.Value,
                WebConnection.AsString(reader[1]),
                WebConnection.AsString(reader[2]),
                ParseJson(WebConnection.AsString(reader[3])),
                reader.GetBoolean(4));
        }, ct);

    public Task<IReadOnlyList<IncidentDto>> GetOpenIncidentsAsync(CancellationToken ct) =>
        RunAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT TOP (@max) {IncidentColumns} FROM chk.Incident WHERE EndedAtUtc IS NULL ORDER BY StartedAtUtc DESC, Id DESC;";
            cmd.Parameters.Add("@max", SqlDbType.Int).Value = MaxRows;
            return await ReadIncidentsAsync(cmd, ct);
        }, ct);

    /// <summary>開始時刻が [fromUtc, toUtc) のインシデント（指定がなければ制限なし）。</summary>
    public Task<IReadOnlyList<IncidentDto>> GetIncidentsAsync(DateTime? fromUtc, DateTime? toUtc, IncidentKind? kind, CancellationToken ct) =>
        RunAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT TOP (@max) {IncidentColumns} FROM chk.Incident
                WHERE (@from IS NULL OR StartedAtUtc >= @from)
                  AND (@to IS NULL OR StartedAtUtc < @to)
                  AND (@kind IS NULL OR Kind = @kind)
                ORDER BY StartedAtUtc DESC, Id DESC;
                """;
            cmd.Parameters.Add("@max", SqlDbType.Int).Value = MaxRows;
            cmd.Parameters.Add("@from", SqlDbType.DateTime2).Value = WebConnection.Db(fromUtc);
            cmd.Parameters.Add("@to", SqlDbType.DateTime2).Value = WebConnection.Db(toUtc);
            cmd.Parameters.Add("@kind", SqlDbType.TinyInt).Value = kind is null ? DBNull.Value : (byte)kind.Value;
            return await ReadIncidentsAsync(cmd, ct);
        }, ct);

    /// <summary>インシデントの詳細（拡張イベントの生 XML と通知の送信履歴を含む）。無ければ null。</summary>
    public Task<IncidentDetailDto?> GetIncidentAsync(long id, CancellationToken ct) =>
        RunAsync(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {IncidentColumns} FROM chk.Incident WHERE Id = @id;
                SELECT TOP (@max) Id, EventTimeUtc, ReceivedAtUtc, MonitorLoop, BlockedSpid, BlockingSpid, CAST(EventXml AS nvarchar(max))
                FROM chk.BlockingEvent WHERE IncidentId = @id ORDER BY EventTimeUtc DESC, Id DESC;
                SELECT TOP (@max) Id, AtUtc, ToAddresses, Subject, Succeeded, Error
                FROM chk.MailLog WHERE IncidentId = @id ORDER BY AtUtc DESC, Id DESC;
                """;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@max", SqlDbType.Int).Value = MaxRows;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            var incident = ReadIncident(reader);

            await reader.NextResultAsync(ct);
            var events = new List<BlockingEventDto>();
            while (await reader.ReadAsync(ct))
            {
                events.Add(new BlockingEventDto(
                    reader.GetInt64(0),
                    WebConnection.AsUtc(reader[1])!.Value,
                    WebConnection.AsUtc(reader[2])!.Value,
                    reader.IsDBNull(3) ? null : reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    reader.GetString(6)));
            }

            await reader.NextResultAsync(ct);
            var mails = new List<MailLogDto>();
            while (await reader.ReadAsync(ct))
            {
                mails.Add(new MailLogDto(
                    reader.GetInt64(0),
                    WebConnection.AsUtc(reader[1])!.Value,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetBoolean(4),
                    WebConnection.AsString(reader[5])));
            }
            return new IncidentDetailDto(incident, events, mails);
        }, ct);

    /// <summary>日時が [fromUtc, toUtc) の操作ログ（指定がなければ制限なし）。</summary>
    public Task<IReadOnlyList<OperationLogDto>> GetOperationsAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct) =>
        RunAsync<IReadOnlyList<OperationLogDto>>(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT TOP (@max) Id, AtUtc, UserName, Action, Spid, TargetLogin, TargetHost, TargetSql, Reason, Succeeded, Detail
                FROM chk.OperationLog
                WHERE (@from IS NULL OR AtUtc >= @from) AND (@to IS NULL OR AtUtc < @to)
                ORDER BY AtUtc DESC, Id DESC;
                """;
            cmd.Parameters.Add("@max", SqlDbType.Int).Value = MaxRows;
            cmd.Parameters.Add("@from", SqlDbType.DateTime2).Value = WebConnection.Db(fromUtc);
            cmd.Parameters.Add("@to", SqlDbType.DateTime2).Value = WebConnection.Db(toUtc);
            var list = new List<OperationLogDto>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new OperationLogDto(
                    reader.GetInt64(0),
                    WebConnection.AsUtc(reader[1])!.Value,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    WebConnection.AsString(reader[5]),
                    WebConnection.AsString(reader[6]),
                    WebConnection.AsString(reader[7]),
                    WebConnection.AsString(reader[8]),
                    reader.GetBoolean(9),
                    WebConnection.AsString(reader[10])));
            }
            return list;
        }, ct);

    private async Task<T> RunAsync<T>(Func<SqlConnection, Task<T>> action, CancellationToken ct)
    {
        try
        {
            await using var conn = await WebConnection.OpenAsync(_connectionString, ct);
            return await action(conn);
        }
        catch (SqlException ex) when (ex.Number == CheckerNotReadyException.InvalidObjectName)
        {
            throw new CheckerNotReadyException(ex);
        }
    }

    private static async Task<IReadOnlyList<IncidentDto>> ReadIncidentsAsync(SqlCommand cmd, CancellationToken ct)
    {
        var list = new List<IncidentDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) list.Add(ReadIncident(reader));
        return list;
    }

    // LoginTime・RequestStart はサーバーのローカル時刻、それ以外（*Utc）は UTC
    private static IncidentDto ReadIncident(SqlDataReader r) => new(
        r.GetInt64(0),
        (IncidentKind)r.GetByte(1),
        r.GetString(2),
        WebConnection.AsUtc(r[3])!.Value,
        WebConnection.AsUtc(r[4])!.Value,
        WebConnection.AsUtc(r[5]),
        r.GetInt64(6),
        r.GetInt32(7),
        r.GetInt32(8),
        WebConnection.AsString(r[9]),
        WebConnection.AsString(r[10]),
        WebConnection.AsString(r[11]),
        WebConnection.AsLocal(r[12]),
        WebConnection.AsLocal(r[13]),
        WebConnection.AsString(r[14]),
        WebConnection.AsString(r[15]),
        WebConnection.AsUtc(r[16]),
        r.GetInt32(17));

    private static JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
