namespace ShareSystemChecker.Batch.Detection;

/// <summary>blocked_process_report 内の 1 プロセス（待たされた側／待たせた側）の情報。</summary>
public sealed record ProcessInfo(int Spid, string? LoginName, string? HostName, string? ClientApp,
    DateTime? LastBatchStarted, long? XactId, string? LockMode, string? WaitResource,
    long WaitTimeMs, string? InputBuffer, int? CurrentDb);

/// <summary>blocked_process_report イベント 1 件。EventTimeUtc は UTC、LastBatchStarted はサーバーのローカル時刻（Kind Unspecified）。</summary>
public sealed record BlockedProcessReport(DateTime EventTimeUtc, int DatabaseId, long MonitorLoop,
    ProcessInfo Blocked, ProcessInfo Blocking, string EventXml);

public static class BlockedProcessReportExtensions
{
    /// <summary>待たされた側が Sch-M（スキーマ変更ロック）待ちか。</summary>
    public static bool IsSchemaModWait(this BlockedProcessReport r) =>
        string.Equals(r.Blocked.LockMode, "Sch-M", StringComparison.OrdinalIgnoreCase);
}
