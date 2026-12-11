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

    // blocked_process_report はブロック継続中に閾値秒ごとに出直し EventTimeUtc が変わるため、時刻は Key に使えない。
    // LastBatchStarted が無い場合は spid・ログイン・ホストで代用する。
    // 同じ spid・ログイン・ホストの別バッチを同じインシデントにまとめる可能性があるが、メール大量送信より害は小さい。
    private static string Key(ProcessInfo h, BlockingChain c) =>
        h.LastBatchStarted is { } t
            ? $"B:{h.Spid}:{Fmt(t)}"
            : $"B:{h.Spid}:-:{h.LoginName}:{h.HostName}";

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
            Key(h, c),
            c.EventTimeUtc, c.MaxWaitMs, c.BlockedCount, subject,
            blockedReport?.Blocked.InputBuffer?.Trim());
    }

    /// <summary>長時間実行セッションから検出結果を作る。</summary>
    public static Detection FromLongRunning(SessionSnapshot s, long elapsedMs, DateTime nowUtc) =>
        new(IncidentKind.LongRunning, $"L:{s.Spid}:{Fmt(s.LoginTime)}:{Fmt(s.RequestStart)}",
            nowUtc, elapsedMs, 0, s, null);
}
