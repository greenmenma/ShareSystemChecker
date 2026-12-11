using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class MailComposerTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private static Incident Make(IncidentKind kind) => new()
    {
        Id = 1, Kind = kind, StartedAtUtc = Now.AddMinutes(-12), MaxDurationMs = 720000, MaxBlockedCount = 3,
        Spid = 55, LoginName = "app_user", HostName = "HOST1", ProgramName = "App1",
        LoginTime = Now.AddHours(-1), SqlText = "SELECT 1", BlockedSqlText = "ALTER VIEW v AS SELECT 2",
    };

    private static readonly MailOptions Opt = new() { ScreenUrl = "https://example.invalid/checker" };

    [Fact]
    public void Compose_update_blocked_subject_and_body()
    {
        var m = MailComposer.Compose(Make(IncidentKind.UpdateBlocked), Opt, Now);
        Assert.Equal("[ShareSystemChecker][警告（更新停止）] spid 55 app_user 12分", m.Subject);
        Assert.Contains("SELECT 1", m.Body);
        Assert.Contains("ALTER VIEW v AS SELECT 2", m.Body);
        Assert.Contains("https://example.invalid/checker", m.Body);
        Assert.Contains("HOST1", m.Body);
        // 12:00 日本時間 (UTC+9) = 03:00 UTC - 12分 → 11:48
        Assert.Contains("2026-12-11 11:48", m.Body);
    }

    [Fact]
    public void Compose_resend_has_continuation_prefix()
    {
        var i = Make(IncidentKind.Blocking);
        i.LastNotifiedAtUtc = Now.AddMinutes(-30);
        i.NotifiedKind = IncidentKind.Blocking;
        var m = MailComposer.Compose(i, Opt, Now);
        Assert.StartsWith("[継続][ShareSystemChecker][警告（ブロッキング）]", m.Subject);
    }

    [Fact]
    public void Compose_escalation_has_no_continuation_prefix()
    {
        var i = Make(IncidentKind.Blocking);
        i.LastNotifiedAtUtc = Now.AddMinutes(-5);
        i.NotifiedKind = IncidentKind.LongRunning;
        var m = MailComposer.Compose(i, Opt, Now);
        Assert.StartsWith("[ShareSystemChecker]", m.Subject);
    }

    [Fact]
    public void Compose_subject_strips_control_characters()
    {
        var i = Make(IncidentKind.Blocking);
        i.LoginName = "a\r\nBcc: x@example.invalid\tb";
        var m = MailComposer.Compose(i, Opt, Now);
        Assert.DoesNotContain('\r', m.Subject);
        Assert.DoesNotContain('\n', m.Subject);
        Assert.DoesNotContain('\t', m.Subject);
    }
}
