namespace ShareSystemChecker.Batch.Incidents;

/// <summary>インシデントの種別。大きいほど深刻（昇格のみ・降格なし）。</summary>
public enum IncidentKind : byte { LongRunning = 0, Blocking = 1, UpdateBlocked = 2 }

/// <summary>chk.Incident の 1 行。プロパティ名は列名と同じ。</summary>
public sealed class Incident
{
    public long Id { get; set; }
    public IncidentKind Kind { get; set; }
    public string IncidentKey { get; set; } = "";
    public DateTime StartedAtUtc { get; set; }
    public DateTime LastSeenAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public long MaxDurationMs { get; set; }
    public int MaxBlockedCount { get; set; }
    public int Spid { get; set; }
    public string? LoginName { get; set; }
    public string? HostName { get; set; }
    public string? ProgramName { get; set; }
    public DateTime? LoginTime { get; set; }
    public DateTime? RequestStart { get; set; }
    public string? SqlText { get; set; }
    public string? BlockedSqlText { get; set; }
    public DateTime? LastNotifiedAtUtc { get; set; }
    public IncidentKind? NotifiedKind { get; set; }
    public int NotifyCount { get; set; }
}
