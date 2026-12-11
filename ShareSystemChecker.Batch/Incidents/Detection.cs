using System.Globalization;
using ShareSystemChecker.Batch.Detection;

namespace ShareSystemChecker.Batch.Incidents;

/// <summary>検出対象セッションのスナップショット。</summary>
public sealed record SessionSnapshot(int Spid, string? LoginName, string? HostName, string? ProgramName,
    DateTime? LoginTime, DateTime? RequestStart, string? SqlText);

/// <summary>1 回の検出結果（インシデントの元になる）。</summary>
public sealed record Detection(IncidentKind Kind, string Key, DateTime DetectedAtUtc, long DurationMs,
    int BlockedCount, SessionSnapshot Subject, string? BlockedSqlText);

public static class DetectionFactory
{
    private static string Fmt(DateTime? t) => t?.ToString("O", CultureInfo.InvariantCulture) ?? "";

    /// <summary>ブロッキング連鎖から検出結果を作る。</summary>
    public static Detection FromChain(BlockingChain c)
    {
        var h = c.Head;
        // 待たされた側の SQL：Sch-M 待ちがあればそれ、なければ待ち時間が最長のもの
        var blockedReport = c.Reports.FirstOrDefault(r => r.IsSchemaModWait())
            ?? c.Reports.OrderByDescending(r => r.Blocked.WaitTimeMs).FirstOrDefault();
        var subject = new SessionSnapshot(h.Spid, h.LoginName, h.HostName, h.ClientApp, null,
            h.LastBatchStarted, h.InputBuffer?.Trim());
        return new Detection(
            c.HasSchemaModWait ? IncidentKind.UpdateBlocked : IncidentKind.Blocking,
            // LastBatchStarted が無いと同じ spid の別セッションと衝突するため、連鎖の EventTimeUtc で代用する
            $"B:{h.Spid}:{Fmt(h.LastBatchStarted ?? c.EventTimeUtc)}",
            c.EventTimeUtc, c.MaxWaitMs, c.BlockedCount, subject,
            blockedReport?.Blocked.InputBuffer?.Trim());
    }

    /// <summary>長時間実行セッションから検出結果を作る。</summary>
    public static Detection FromLongRunning(SessionSnapshot s, long elapsedMs, DateTime nowUtc) =>
        new(IncidentKind.LongRunning, $"L:{s.Spid}:{Fmt(s.LoginTime)}:{Fmt(s.RequestStart)}",
            nowUtc, elapsedMs, 0, s, null);
}
