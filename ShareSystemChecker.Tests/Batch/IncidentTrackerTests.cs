using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Options;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class IncidentTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 1, 0, 0, DateTimeKind.Utc);

    private static IncidentTracker Tracker(MailOptions? mail = null) =>
        new(new MonitorOptions(), mail ?? new MailOptions());

    private static Detection D(IncidentKind kind, DateTime at, string key = "B:1:x", long dur = 1000, int cnt = 1) =>
        new(kind, key, at, dur, cnt, new SessionSnapshot(1, "u", "h", "app", null, null, "sql"), "bsql");

    [Fact]
    public void Apply_same_key_updates_without_renotify_within_suppress()
    {
        var t = Tracker();
        var r1 = t.Apply([], [D(IncidentKind.Blocking, T0)], T0);
        var inc = Assert.Single(r1.ToNotify);
        inc.LastNotifiedAtUtc = T0; inc.NotifiedKind = inc.Kind; // 送信成功を反映

        var r2 = t.Apply([inc], [D(IncidentKind.Blocking, T0.AddMinutes(29), dur: 5000, cnt: 3)], T0.AddMinutes(29));
        Assert.Empty(r2.ToNotify);
        Assert.Same(inc, Assert.Single(r2.Upserts));
        Assert.Equal(5000, inc.MaxDurationMs);
        Assert.Equal(3, inc.MaxBlockedCount);
        Assert.Equal(T0.AddMinutes(29), inc.LastSeenAtUtc);
    }

    [Fact]
    public void Apply_renotifies_after_suppress_minutes()
    {
        var t = Tracker();
        var inc = t.Apply([], [D(IncidentKind.Blocking, T0)], T0).ToNotify.Single();
        inc.LastNotifiedAtUtc = T0; inc.NotifiedKind = inc.Kind;
        var r = t.Apply([inc], [D(IncidentKind.Blocking, T0.AddMinutes(30))], T0.AddMinutes(30));
        Assert.Single(r.ToNotify);
    }

    [Fact]
    public void Apply_escalation_to_UpdateBlocked_notifies_immediately()
    {
        var t = Tracker();
        var inc = t.Apply([], [D(IncidentKind.Blocking, T0)], T0).ToNotify.Single();
        inc.LastNotifiedAtUtc = T0; inc.NotifiedKind = inc.Kind;
        var r = t.Apply([inc], [D(IncidentKind.UpdateBlocked, T0.AddMinutes(1))], T0.AddMinutes(1));
        Assert.Single(r.ToNotify);
        Assert.Equal(IncidentKind.UpdateBlocked, inc.Kind);
        // 降格はしない
        t.Apply([inc], [D(IncidentKind.Blocking, T0.AddMinutes(2))], T0.AddMinutes(2));
        Assert.Equal(IncidentKind.UpdateBlocked, inc.Kind);
    }

    [Fact]
    public void Apply_closes_after_close_minutes_without_detection()
    {
        var t = Tracker();
        var inc = t.Apply([], [D(IncidentKind.Blocking, T0)], T0).Upserts.Single();
        var r1 = t.Apply([inc], [], T0.AddMinutes(4));
        Assert.Empty(r1.Closed);
        var r2 = t.Apply([inc], [], T0.AddMinutes(5));
        Assert.Same(inc, Assert.Single(r2.Closed));
        Assert.Contains(inc, r2.Upserts);
        Assert.Equal(T0, inc.EndedAtUtc);
    }

    [Fact]
    public void Apply_kind_not_in_NotifyKinds_is_recorded_but_not_notified()
    {
        var t = Tracker(new MailOptions { NotifyKinds = [IncidentKind.UpdateBlocked] });
        var r = t.Apply([], [D(IncidentKind.Blocking, T0)], T0);
        Assert.Single(r.Upserts);
        Assert.Empty(r.ToNotify);
    }

    [Fact]
    public void Apply_merges_same_key_detections_in_one_call()
    {
        var r = Tracker().Apply([], [D(IncidentKind.Blocking, T0, cnt: 2), D(IncidentKind.UpdateBlocked, T0, cnt: 4)], T0);
        var inc = Assert.Single(r.Upserts);
        Assert.Equal(IncidentKind.UpdateBlocked, inc.Kind);
        Assert.Equal(4, inc.MaxBlockedCount);
        Assert.Single(r.ToNotify);
    }

    [Fact]
    public void Apply_stale_replayed_detection_is_recorded_and_closed_without_notify()
    {
        var now = T0.AddMinutes(60);
        var r = Tracker().Apply([], [D(IncidentKind.Blocking, T0)], now);
        var inc = Assert.Single(r.Upserts);
        Assert.Same(inc, Assert.Single(r.Closed));
        Assert.Equal(T0, inc.EndedAtUtc);
        Assert.Empty(r.ToNotify);
    }

    [Fact]
    public void Apply_stale_detection_does_not_extend_open_incident()
    {
        var t = Tracker();
        var inc = t.Apply([], [D(IncidentKind.Blocking, T0)], T0).Upserts.Single();
        var now = T0.AddMinutes(60);
        var r = t.Apply([inc], [D(IncidentKind.Blocking, T0.AddMinutes(1))], now);
        Assert.Same(inc, Assert.Single(r.Closed));
        Assert.Equal(T0.AddMinutes(1), inc.EndedAtUtc);
        Assert.Empty(r.ToNotify);
    }

    [Fact]
    public void Apply_normal_delay_does_not_close()
    {
        var r = Tracker().Apply([], [D(IncidentKind.Blocking, T0)], T0.AddSeconds(30));
        Assert.Empty(r.Closed);
        Assert.Single(r.ToNotify);
    }
}
