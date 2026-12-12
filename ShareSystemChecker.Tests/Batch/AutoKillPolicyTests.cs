using Microsoft.Extensions.Logging.Abstractions;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;
using ShareSystemChecker.Batch.Sql;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class AutoKillPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = new(2026, 12, 11, 11, 50, 0, DateTimeKind.Unspecified);

    private static Incident Inc(Action<Incident>? f = null)
    {
        var i = new Incident
        {
            Id = 1, Kind = IncidentKind.UpdateBlocked, Spid = 60, LoginName = "reader",
            RequestStart = Start, MaxDurationMs = 120_000, SqlText = "SELECT 1",
        };
        f?.Invoke(i);
        return i;
    }

    private static LiveSessionState Live(Func<LiveSessionState, LiveSessionState>? f = null)
    {
        var l = new LiveSessionState(60, new DateTime(2026, 12, 11, 9, 0, 0), Start, false, true);
        return f is null ? l : f(l);
    }

    private static AutoKillOptions On(Action<AutoKillOptions>? f = null)
    {
        var o = new AutoKillOptions { Enabled = true };
        f?.Invoke(o);
        return o;
    }

    [Fact]
    public void Disabled_never_kills() =>
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(), new AutoKillOptions(), Now).Kill);

    [Fact]
    public void Defaults_are_safe()
    {
        var o = new AutoKillOptions();
        Assert.False(o.Enabled);
        Assert.Equal(60, o.MinBlockedSeconds);
        Assert.Empty(o.ExcludeLogins);
    }

    [Fact]
    public void Kills_reader_blocking_schema_mod_after_min_seconds()
    {
        var d = AutoKillPolicy.Decide(Inc(), Live(), On(), Now);
        Assert.True(d.Kill);
        Assert.False(string.IsNullOrEmpty(d.Reason));
    }

    [Fact]
    public void Does_not_kill_before_min_seconds() =>
        Assert.False(AutoKillPolicy.Decide(Inc(i => i.MaxDurationMs = 59_999), Live(), On(), Now).Kill);

    [Fact]
    public void Does_not_kill_writer() =>
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(l => l with { HasWriteActivity = true }), On(), Now).Kill);

    [Fact]
    public void Does_not_kill_when_spid_reused()
    {
        var reused = Live(l => l with { LastRequestStart = Start.AddMinutes(5) });
        Assert.False(AutoKillPolicy.Decide(Inc(), reused, On(), Now).Kill);
        // ログイン時刻が分かっていて不一致の場合も切らない
        var inc = Inc(i => i.LoginTime = new DateTime(2026, 12, 11, 8, 0, 0));
        Assert.False(AutoKillPolicy.Decide(inc, Live(), On(), Now).Kill);
    }

    [Fact]
    public void Does_not_kill_excluded_login() =>
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(), On(o => o.ExcludeLogins = ["READER"]), Now).Kill);

    [Fact]
    public void Does_not_kill_plain_blocking()
    {
        Assert.False(AutoKillPolicy.Decide(Inc(i => i.Kind = IncidentKind.Blocking), Live(), On(), Now).Kill);
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(l => l with { IsBlockingSchemaModWaiter = false }), On(), Now).Kill);
        Assert.False(AutoKillPolicy.Decide(Inc(), null, On(), Now).Kill);
    }

    [Fact]
    public void Does_not_kill_when_RequestStart_null()
    {
        var d = AutoKillPolicy.Decide(Inc(i => i.RequestStart = null), Live(), On(), Now);
        Assert.False(d.Kill);
        Assert.Contains("同一性を確認できない", d.Reason);
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(l => l with { LastRequestStart = null }), On(), Now).Kill);
    }

    [Fact]
    public void Matches_within_one_second_tolerance()
    {
        Assert.True(AutoKillPolicy.Decide(Inc(), Live(l => l with { LastRequestStart = Start.AddMilliseconds(1000) }), On(), Now).Kill);
        Assert.True(AutoKillPolicy.Decide(Inc(), Live(l => l with { LastRequestStart = Start.AddMilliseconds(-1000) }), On(), Now).Kill);
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(l => l with { LastRequestStart = Start.AddMilliseconds(1001) }), On(), Now).Kill);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Does_not_kill_when_login_unknown(string? login)
    {
        var d = AutoKillPolicy.Decide(Inc(i => i.LoginName = login), Live(), On(o => o.ExcludeLogins = ["other"]), Now);
        Assert.False(d.Kill);
        Assert.Contains("ログイン名が不明", d.Reason);
    }

    [Fact]
    public void Does_not_kill_closed_incident() =>
        Assert.False(AutoKillPolicy.Decide(Inc(i => i.EndedAtUtc = Now), Live(), On(), Now).Kill);

    [Fact]
    public void Does_not_kill_when_live_spid_differs() =>
        Assert.False(AutoKillPolicy.Decide(Inc(), Live(l => l with { Spid = 61 }), On(), Now).Kill);

    [Fact]
    public void Kills_at_exact_min_blocked_boundary() =>
        Assert.True(AutoKillPolicy.Decide(Inc(i => i.MaxDurationMs = 60_000), Live(), On(), Now).Kill);

    // ---- Executor ----
    private sealed class FakeLive(LiveSessionState? s) : ILiveSessionSource
    {
        public int Calls;
        public Task<LiveSessionState?> GetAsync(int spid, string db, CancellationToken ct) { Calls++; return Task.FromResult(s); }
    }

    private sealed class ThrowOnceLive(LiveSessionState? s) : ILiveSessionSource
    {
        public int Calls;
        public Task<LiveSessionState?> GetAsync(int spid, string db, CancellationToken ct)
        {
            if (Calls++ == 0) throw new InvalidOperationException("DB 接続失敗");
            return Task.FromResult(s);
        }
    }

    private sealed class FakeKiller(bool fail = false) : ISessionKiller
    {
        public List<int> Killed { get; } = [];
        public Task KillAsync(int spid, CancellationToken ct)
        {
            Killed.Add(spid);
            if (fail) throw new InvalidOperationException("kill 失敗");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeOps : IOperationLog
    {
        public List<(string User, string Action, SessionSnapshot? T, string? Reason, bool Ok, string? Detail)> Rows { get; } = [];
        public Task AddOperationAsync(string user, string action, SessionSnapshot? target, string? reason, bool ok,
            string? detail, CancellationToken ct)
        { Rows.Add((user, action, target, reason, ok, detail)); return Task.CompletedTask; }
    }

    private sealed class FakeMail : IMailSender
    {
        public List<MailMessageData> Sent { get; } = [];
        public Task SendAsync(IReadOnlyList<string> to, MailMessageData msg, CancellationToken ct)
        { Sent.Add(msg); return Task.CompletedTask; }
    }

    private static AutoKillExecutor Exec(ILiveSessionSource l, FakeKiller k, FakeOps ops, FakeMail m, AutoKillOptions o,
        MailOptions? mo = null) =>
        new(l, k, ops, m, o, new MonitorOptions { DatabaseName = "db" },
            mo ?? new MailOptions { Host = "h", To = ["a@example.com"] }, NullLogger<AutoKillExecutor>.Instance);

    [Fact]
    public async Task Executor_disabled_makes_no_calls()
    {
        var l = new FakeLive(Live()); var k = new FakeKiller(); var ops = new FakeOps(); var m = new FakeMail();
        await Exec(l, k, ops, m, new AutoKillOptions()).RunAsync([Inc()], Now, CancellationToken.None);
        Assert.Equal(0, l.Calls);
        Assert.Empty(k.Killed); Assert.Empty(ops.Rows); Assert.Empty(m.Sent);
    }

    [Fact]
    public async Task Executor_kills_logs_and_mails_on_decision()
    {
        var l = new FakeLive(Live()); var k = new FakeKiller(); var ops = new FakeOps(); var m = new FakeMail();
        // 同じ spid の重複インシデントでも 1 回しか切らない。終了済み・別種別は対象外
        var open = new[] { Inc(), Inc(i => i.Id = 2), Inc(i => { i.Id = 3; i.Spid = 61; i.EndedAtUtc = Now; }),
            Inc(i => { i.Id = 4; i.Spid = 62; i.Kind = IncidentKind.Blocking; }) };
        await Exec(l, k, ops, m, On()).RunAsync(open, Now, CancellationToken.None);
        Assert.Equal([60], k.Killed);
        var row = Assert.Single(ops.Rows);
        Assert.Equal("Batch(自動)", row.User);
        Assert.Equal("AutoKill", row.Action);
        Assert.True(row.Ok);
        Assert.Equal(60, row.T!.Spid);
        var mail = Assert.Single(m.Sent);
        Assert.Equal("[ShareSystemChecker][自動切断] spid 60 reader", mail.Subject);
    }

    [Fact]
    public async Task Executor_kill_failure_is_logged_and_does_not_throw()
    {
        var l = new FakeLive(Live()); var k = new FakeKiller(fail: true); var ops = new FakeOps(); var m = new FakeMail();
        await Exec(l, k, ops, m, On()).RunAsync([Inc()], Now, CancellationToken.None);
        var row = Assert.Single(ops.Rows);
        Assert.False(row.Ok);
        Assert.Contains("kill 失敗", row.Detail);
        Assert.EndsWith(" 失敗", Assert.Single(m.Sent).Subject);
    }

    [Fact]
    public async Task Executor_continues_after_one_failure()
    {
        var l = new ThrowOnceLive(Live()); var k = new FakeKiller(); var ops = new FakeOps(); var m = new FakeMail();
        await Exec(l, k, ops, m, On()).RunAsync([Inc(), Inc(i => { i.Id = 2; i.Spid = 60; })], Now, CancellationToken.None);
        Assert.Equal(2, l.Calls);
        Assert.Equal([60], k.Killed);
    }

    [Fact]
    public async Task Executor_skips_mail_when_no_recipients()
    {
        var l = new FakeLive(Live()); var k = new FakeKiller(); var ops = new FakeOps(); var m = new FakeMail();
        await Exec(l, k, ops, m, On(), new MailOptions { Host = "h", To = [] }).RunAsync([Inc()], Now, CancellationToken.None);
        Assert.Equal([60], k.Killed);
        Assert.Single(ops.Rows);
        Assert.Empty(m.Sent);
    }
}
