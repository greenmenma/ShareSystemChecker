using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Incidents;

/// <summary>Upserts は新規・変更・終了したもの全て、Closed はそのうち今回終了したもの、ToNotify は通知すべきもの。</summary>
public sealed record TrackerResult(IReadOnlyList<Incident> Upserts, IReadOnlyList<Incident> ToNotify,
    IReadOnlyList<Incident> Closed);

/// <summary>検出結果を open なインシデントに反映し、通知・終了を判定する（純粋ロジック）。LastNotifiedAtUtc は送信成功後に呼び出し側が設定する。</summary>
public sealed class IncidentTracker(MonitorOptions monitor, MailOptions mail)
{
    public TrackerResult Apply(IReadOnlyList<Incident> open, IReadOnlyList<Detection> detections, DateTime nowUtc)
    {
        var byKey = new Dictionary<string, Incident>();
        foreach (var i in open) byKey[i.IncidentKey] = i;

        var touched = new List<Incident>();
        var seen = new HashSet<string>();
        foreach (var d in detections)
        {
            seen.Add(d.Key);
            if (byKey.TryGetValue(d.Key, out var inc))
            {
                if (d.DetectedAtUtc > inc.LastSeenAtUtc) inc.LastSeenAtUtc = d.DetectedAtUtc;
                if (d.DurationMs > inc.MaxDurationMs) inc.MaxDurationMs = d.DurationMs;
                if (d.BlockedCount > inc.MaxBlockedCount) inc.MaxBlockedCount = d.BlockedCount;
                if (d.Kind > inc.Kind) inc.Kind = d.Kind; // 昇格のみ
                inc.SqlText ??= d.Subject.SqlText;
                inc.BlockedSqlText ??= d.BlockedSqlText;
            }
            else
            {
                inc = new Incident
                {
                    Kind = d.Kind,
                    IncidentKey = d.Key,
                    StartedAtUtc = d.DetectedAtUtc,
                    LastSeenAtUtc = d.DetectedAtUtc,
                    MaxDurationMs = d.DurationMs,
                    MaxBlockedCount = d.BlockedCount,
                    Spid = d.Subject.Spid,
                    LoginName = d.Subject.LoginName,
                    HostName = d.Subject.HostName,
                    ProgramName = d.Subject.ProgramName,
                    LoginTime = d.Subject.LoginTime,
                    RequestStart = d.Subject.RequestStart,
                    SqlText = d.Subject.SqlText,
                    BlockedSqlText = d.BlockedSqlText,
                };
                byKey[d.Key] = inc;
            }
            if (!touched.Contains(inc)) touched.Add(inc);
        }

        var toNotify = new List<Incident>();
        foreach (var inc in touched)
            if (ShouldNotify(inc, nowUtc)) toNotify.Add(inc);

        var closed = new List<Incident>();
        foreach (var inc in open)
        {
            if (seen.Contains(inc.IncidentKey) || inc.EndedAtUtc != null) continue;
            if (nowUtc - inc.LastSeenAtUtc >= TimeSpan.FromMinutes(monitor.IncidentCloseMinutes))
            {
                inc.EndedAtUtc = inc.LastSeenAtUtc;
                closed.Add(inc);
            }
        }

        return new TrackerResult([.. touched, .. closed], toNotify, closed);
    }

    private bool ShouldNotify(Incident inc, DateTime nowUtc)
    {
        if (!mail.NotifyKinds.Contains(inc.Kind)) return false;
        if (inc.LastNotifiedAtUtc is null) return true;
        if (nowUtc - inc.LastNotifiedAtUtc.Value >= TimeSpan.FromMinutes(mail.SuppressMinutes)) return true;
        return inc.NotifiedKind is { } nk && nk < inc.Kind;
    }
}
