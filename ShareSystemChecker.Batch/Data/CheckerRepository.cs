using System.Data;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.Data;

/// <summary>chk.MonitorSetting の 1 行（Web が有効化時に書き込む）。</summary>
public sealed record MonitorSettingRow(int? OriginalThresholdSeconds, string XeFilePath, int DatabaseId,
    DateTime EnabledAtUtc, string? EnabledBy);

/// <summary>専用 DB（chk スキーマ）への読み書き。*Utc の列は UTC で扱う。</summary>
public sealed class CheckerRepository(string checkerConnectionString) : INotificationStore, AutoKill.IOperationLog
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(checkerConnectionString);

    private Task<SqlConnection> OpenAsync(CancellationToken ct) => BatchConnection.OpenAsync(_connectionString, ct);

    private const string IncidentColumns = """
        Id, Kind, IncidentKey, StartedAtUtc, LastSeenAtUtc, EndedAtUtc, MaxDurationMs, MaxBlockedCount, Spid,
        LoginName, HostName, ProgramName, LoginTime, RequestStart, SqlText, BlockedSqlText,
        LastNotifiedAtUtc, NotifiedKind, NotifyCount
        """;

    /// <summary>終了していないインシデントを返す。</summary>
    public async Task<IReadOnlyList<Incident>> GetOpenIncidentsAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {IncidentColumns} FROM chk.Incident WHERE EndedAtUtc IS NULL ORDER BY Id;";
        var list = new List<Incident>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new Incident
            {
                Id = r.GetInt64(0),
                Kind = (IncidentKind)r.GetByte(1),
                IncidentKey = r.GetString(2),
                StartedAtUtc = BatchConnection.AsUtc(r[3])!.Value,
                LastSeenAtUtc = BatchConnection.AsUtc(r[4])!.Value,
                EndedAtUtc = BatchConnection.AsUtc(r[5]),
                MaxDurationMs = r.GetInt64(6),
                MaxBlockedCount = r.GetInt32(7),
                Spid = r.GetInt32(8),
                LoginName = BatchConnection.AsString(r[9]),
                HostName = BatchConnection.AsString(r[10]),
                ProgramName = BatchConnection.AsString(r[11]),
                LoginTime = BatchConnection.AsLocal(r[12]),
                RequestStart = BatchConnection.AsLocal(r[13]),
                SqlText = BatchConnection.AsString(r[14]),
                BlockedSqlText = BatchConnection.AsString(r[15]),
                LastNotifiedAtUtc = BatchConnection.AsUtc(r[16]),
                NotifiedKind = r.IsDBNull(17) ? null : (IncidentKind)r.GetByte(17),
                NotifyCount = r.GetInt32(18),
            });
        }
        return list;
    }

    /// <summary>
    /// Tracker の結果（Upserts・Closed）を 1 トランザクションで反映する。Id==0 は INSERT して Id を採番する。
    /// 既存行の通知列（LastNotifiedAtUtc・NotifiedKind・NotifyCount）は MarkNotifiedAsync だけが更新する。
    /// </summary>
    public async Task SaveAsync(TrackerResult result, CancellationToken ct)
    {
        var targets = new List<Incident>();
        foreach (var i in result.Upserts.Concat(result.Closed))
            if (!targets.Any(t => ReferenceEquals(t, i))) targets.Add(i);
        if (targets.Count == 0) return;
        // 既存行の UPDATE（終了処理を含む）を先、INSERT を後にする。
        // 同じキーで「旧インシデントの終了」と「新インシデントの作成」が同時に来ても UX_Incident_OpenKey に違反しないため
        targets = targets.OrderBy(i => i.Id == 0 ? 1 : 0).ToList();

        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var newIds = new List<(Incident Incident, long Id)>();
        foreach (var inc in targets)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            if (inc.Id == 0)
            {
                cmd.CommandText = """
                    INSERT chk.Incident (Kind, IncidentKey, StartedAtUtc, LastSeenAtUtc, EndedAtUtc, MaxDurationMs,
                        MaxBlockedCount, Spid, LoginName, HostName, ProgramName, LoginTime, RequestStart, SqlText,
                        BlockedSqlText, LastNotifiedAtUtc, NotifiedKind, NotifyCount)
                    OUTPUT INSERTED.Id
                    VALUES (@Kind, @IncidentKey, @StartedAtUtc, @LastSeenAtUtc, @EndedAtUtc, @MaxDurationMs,
                        @MaxBlockedCount, @Spid, @LoginName, @HostName, @ProgramName, @LoginTime, @RequestStart, @SqlText,
                        @BlockedSqlText, @LastNotifiedAtUtc, @NotifiedKind, @NotifyCount);
                    """;
                AddIncidentParameters(cmd, inc);
                newIds.Add((inc, (long)(await cmd.ExecuteScalarAsync(ct))!));
            }
            else
            {
                cmd.CommandText = """
                    UPDATE chk.Incident SET Kind = @Kind, LastSeenAtUtc = @LastSeenAtUtc, EndedAtUtc = @EndedAtUtc,
                        MaxDurationMs = @MaxDurationMs, MaxBlockedCount = @MaxBlockedCount,
                        LoginTime = @LoginTime, SqlText = @SqlText, BlockedSqlText = @BlockedSqlText
                    WHERE Id = @Id;
                    """;
                AddIncidentParameters(cmd, inc);
                cmd.Parameters.Add("@Id", SqlDbType.BigInt).Value = inc.Id;
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        // コミットできたものだけ Id を反映する
        foreach (var (inc, id) in newIds) inc.Id = id;
    }

    private static void AddIncidentParameters(SqlCommand cmd, Incident i)
    {
        var p = cmd.Parameters;
        p.Add("@Kind", SqlDbType.TinyInt).Value = (byte)i.Kind;
        p.Add("@IncidentKey", SqlDbType.NVarChar, 200).Value = i.IncidentKey;
        p.Add("@StartedAtUtc", SqlDbType.DateTime2).Value = i.StartedAtUtc;
        p.Add("@LastSeenAtUtc", SqlDbType.DateTime2).Value = i.LastSeenAtUtc;
        p.Add("@EndedAtUtc", SqlDbType.DateTime2).Value = BatchConnection.Db(i.EndedAtUtc);
        p.Add("@MaxDurationMs", SqlDbType.BigInt).Value = i.MaxDurationMs;
        p.Add("@MaxBlockedCount", SqlDbType.Int).Value = i.MaxBlockedCount;
        p.Add("@Spid", SqlDbType.Int).Value = i.Spid;
        p.Add("@LoginName", SqlDbType.NVarChar, 256).Value = BatchConnection.Db(i.LoginName);
        p.Add("@HostName", SqlDbType.NVarChar, 256).Value = BatchConnection.Db(i.HostName);
        p.Add("@ProgramName", SqlDbType.NVarChar, 256).Value = BatchConnection.Db(i.ProgramName);
        p.Add("@LoginTime", SqlDbType.DateTime2).Value = BatchConnection.Db(i.LoginTime);
        p.Add("@RequestStart", SqlDbType.DateTime2).Value = BatchConnection.Db(i.RequestStart);
        p.Add("@SqlText", SqlDbType.NVarChar, -1).Value = BatchConnection.Db(i.SqlText);
        p.Add("@BlockedSqlText", SqlDbType.NVarChar, -1).Value = BatchConnection.Db(i.BlockedSqlText);
        p.Add("@LastNotifiedAtUtc", SqlDbType.DateTime2).Value = BatchConnection.Db(i.LastNotifiedAtUtc);
        p.Add("@NotifiedKind", SqlDbType.TinyInt).Value = i.NotifiedKind is { } k ? (byte)k : DBNull.Value;
        p.Add("@NotifyCount", SqlDbType.Int).Value = i.NotifyCount;
    }

    /// <summary>
    /// blocked_process_report の生データを保存する。各レポートは連鎖（BlockingChainBuilder）の head のキー
    /// （DetectionFactory.FromChain の Key）で incidentIdByKey を引き、IncidentId に結び付ける（無ければ null）。
    /// </summary>
    public async Task AddBlockingEventsAsync(IReadOnlyList<BlockedProcessReport> reports,
        IReadOnlyDictionary<string, long> incidentIdByKey, CancellationToken ct)
    {
        if (reports.Count == 0) return;

        var idByReport = new Dictionary<BlockedProcessReport, long>(ReferenceEqualityComparer.Instance);
        foreach (var chain in BlockingChainBuilder.Build(reports))
        {
            if (!incidentIdByKey.TryGetValue(DetectionFactory.FromChain(chain).Key, out var id)) continue;
            foreach (var r in chain.Reports) idByReport[r] = id;
        }

        var receivedAt = DateTime.UtcNow;
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var r in reports)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT chk.BlockingEvent (IncidentId, EventTimeUtc, ReceivedAtUtc, MonitorLoop, BlockedSpid, BlockingSpid, EventXml)
                VALUES (@IncidentId, @EventTimeUtc, @ReceivedAtUtc, @MonitorLoop, @BlockedSpid, @BlockingSpid, @EventXml);
                """;
            var p = cmd.Parameters;
            p.Add("@IncidentId", SqlDbType.BigInt).Value = idByReport.TryGetValue(r, out var id) ? id : DBNull.Value;
            p.Add("@EventTimeUtc", SqlDbType.DateTime2).Value = r.EventTimeUtc;
            p.Add("@ReceivedAtUtc", SqlDbType.DateTime2).Value = receivedAt;
            p.Add("@MonitorLoop", SqlDbType.BigInt).Value = r.MonitorLoop;
            p.Add("@BlockedSpid", SqlDbType.Int).Value = r.Blocked.Spid;
            p.Add("@BlockingSpid", SqlDbType.Int).Value = r.Blocking.Spid;
            p.Add("@EventXml", SqlDbType.Xml).Value = r.EventXml;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>保存済みの blocked_process_report の最大イベント時刻（UTC）。1 件もなければ null。</summary>
    public async Task<DateTime?> GetLastBlockingEventTimeAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MAX(EventTimeUtc) FROM chk.BlockingEvent;";
        return BatchConnection.AsUtc(await cmd.ExecuteScalarAsync(ct) ?? DBNull.Value);
    }

    /// <summary>拡張イベントファイルの読み取り位置。未保存なら (null, null)。</summary>
    public async Task<(string? FileName, long? Offset)> GetXeReadStateAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT FileName, FileOffset FROM chk.XeReadState WHERE Id = 1;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return (null, null);
        return (BatchConnection.AsString(r[0]), r.IsDBNull(1) ? null : r.GetInt64(1));
    }

    public async Task SetXeReadStateAsync(string fileName, long offset, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE chk.XeReadState SET FileName = @FileName, FileOffset = @FileOffset WHERE Id = 1;
            IF @@ROWCOUNT = 0 INSERT chk.XeReadState (Id, FileName, FileOffset) VALUES (1, @FileName, @FileOffset);
            """;
        cmd.Parameters.Add("@FileName", SqlDbType.NVarChar, 400).Value = fileName;
        cmd.Parameters.Add("@FileOffset", SqlDbType.BigInt).Value = offset;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>有効化時の設定。監視が一度も有効化されていなければ null。</summary>
    public async Task<MonitorSettingRow?> GetMonitorSettingAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT OriginalThresholdSeconds, XeFilePath, DatabaseId, EnabledAtUtc, EnabledBy FROM chk.MonitorSetting WHERE Id = 1;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new MonitorSettingRow(
            r.IsDBNull(0) ? null : r.GetInt32(0),
            r.GetString(1),
            r.GetInt32(2),
            BatchConnection.AsUtc(r[3])!.Value,
            BatchConnection.AsString(r[4]));
    }

    /// <summary>通知を送ったことを記録する（送信成功後に呼ぶ）。</summary>
    public async Task MarkNotifiedAsync(long incidentId, IncidentKind kind, DateTime atUtc, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE chk.Incident SET LastNotifiedAtUtc = @At, NotifiedKind = @Kind, NotifyCount = NotifyCount + 1
            WHERE Id = @Id;
            """;
        cmd.Parameters.Add("@At", SqlDbType.DateTime2).Value = atUtc;
        cmd.Parameters.Add("@Kind", SqlDbType.TinyInt).Value = (byte)kind;
        cmd.Parameters.Add("@Id", SqlDbType.BigInt).Value = incidentId;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AddMailLogAsync(long incidentId, string to, string subject, bool ok, string? error, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT chk.MailLog (AtUtc, IncidentId, ToAddresses, Subject, Succeeded, Error)
            VALUES (SYSUTCDATETIME(), @IncidentId, @To, @Subject, @Ok, @Error);
            """;
        cmd.Parameters.Add("@IncidentId", SqlDbType.BigInt).Value = incidentId;
        cmd.Parameters.Add("@To", SqlDbType.NVarChar, 1000).Value = to;
        cmd.Parameters.Add("@Subject", SqlDbType.NVarChar, 500).Value = subject;
        cmd.Parameters.Add("@Ok", SqlDbType.Bit).Value = ok;
        cmd.Parameters.Add("@Error", SqlDbType.NVarChar, -1).Value = BatchConnection.Db(error);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>操作ログ（自動切断など）を記録する。target が null なら対象セッション列は null。</summary>
    public async Task AddOperationAsync(string user, string action, SessionSnapshot? target, string? reason, bool ok,
        string? detail, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT chk.OperationLog (AtUtc, UserName, Action, Spid, TargetLogin, TargetHost, TargetSql, Reason, Succeeded, Detail)
            VALUES (SYSUTCDATETIME(), @User, @Action, @Spid, @Login, @Host, @Sql, @Reason, @Ok, @Detail);
            """;
        var p = cmd.Parameters;
        p.Add("@User", SqlDbType.NVarChar, 256).Value = user;
        p.Add("@Action", SqlDbType.NVarChar, 50).Value = action;
        p.Add("@Spid", SqlDbType.Int).Value = target is null ? DBNull.Value : target.Spid;
        p.Add("@Login", SqlDbType.NVarChar, 256).Value = BatchConnection.Db(target?.LoginName);
        p.Add("@Host", SqlDbType.NVarChar, 256).Value = BatchConnection.Db(target?.HostName);
        p.Add("@Sql", SqlDbType.NVarChar, -1).Value = BatchConnection.Db(target?.SqlText);
        p.Add("@Reason", SqlDbType.NVarChar, 1000).Value = BatchConnection.Db(reason);
        p.Add("@Ok", SqlDbType.Bit).Value = ok;
        p.Add("@Detail", SqlDbType.NVarChar, -1).Value = BatchConnection.Db(detail);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Batch の生存を記録する（1 行を上書き）。</summary>
    public async Task HeartbeatAsync(string hostName, string version, string settingsJson, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE chk.BatchStatus SET HeartbeatAtUtc = SYSUTCDATETIME(), HostName = @Host, Version = @Version, SettingsJson = @Json
            WHERE Id = 1;
            IF @@ROWCOUNT = 0
                INSERT chk.BatchStatus (Id, HeartbeatAtUtc, HostName, Version, SettingsJson)
                VALUES (1, SYSUTCDATETIME(), @Host, @Version, @Json);
            """;
        cmd.Parameters.Add("@Host", SqlDbType.NVarChar, 256).Value = hostName;
        cmd.Parameters.Add("@Version", SqlDbType.NVarChar, 100).Value = version;
        cmd.Parameters.Add("@Json", SqlDbType.NVarChar, -1).Value = settingsJson;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 保持期間より古い行を消し、消した行数を返す。終了済みインシデント（EndedAtUtc 基準）・生イベント（ReceivedAtUtc）・
    /// メール履歴・操作ログ（AtUtc）が対象。ログの肥大を避けるため少しずつ消す。
    /// </summary>
    public async Task<int> PurgeAsync(int retentionDays, CancellationToken ct)
    {
        string[] deletes =
        [
            "DELETE TOP (5000) FROM chk.BlockingEvent WHERE ReceivedAtUtc < @Cutoff;",
            "DELETE TOP (5000) FROM chk.MailLog WHERE AtUtc < @Cutoff;",
            "DELETE TOP (5000) FROM chk.OperationLog WHERE AtUtc < @Cutoff;",
            "DELETE TOP (5000) FROM chk.Incident WHERE EndedAtUtc IS NOT NULL AND EndedAtUtc < @Cutoff;",
        ];
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var total = 0;
        await using var conn = await OpenAsync(ct);
        foreach (var sql in deletes)
        {
            while (true)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.CommandTimeout = 120;
                cmd.Parameters.Add("@Cutoff", SqlDbType.DateTime2).Value = cutoff;
                var n = await cmd.ExecuteNonQueryAsync(ct);
                total += n;
                if (n < 5000) break;
            }
        }
        return total;
    }
}
