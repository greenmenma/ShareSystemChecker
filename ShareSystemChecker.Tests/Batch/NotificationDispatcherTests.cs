using Microsoft.Extensions.Logging.Abstractions;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class NotificationDispatcherTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private sealed class FakeSender(bool fail) : IMailSender
    {
        public List<(IReadOnlyList<string> To, MailMessageData Msg)> Sent { get; } = [];
        public Task SendAsync(IReadOnlyList<string> to, MailMessageData msg, CancellationToken ct)
        {
            if (fail) throw new InvalidOperationException("smtp down");
            Sent.Add((to, msg));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : INotificationStore
    {
        public List<(long Id, IncidentKind Kind, DateTime At)> Marked { get; } = [];
        public List<(long Id, string To, string Subject, bool Ok, string? Error)> Logs { get; } = [];
        public Task MarkNotifiedAsync(long incidentId, IncidentKind kind, DateTime atUtc, CancellationToken ct)
        { Marked.Add((incidentId, kind, atUtc)); return Task.CompletedTask; }
        public Task AddMailLogAsync(long incidentId, string to, string subject, bool ok, string? error, CancellationToken ct)
        { Logs.Add((incidentId, to, subject, ok, error)); return Task.CompletedTask; }
    }

    private static Incident Inc(long id) => new()
    {
        Id = id, Kind = IncidentKind.Blocking, StartedAtUtc = Now.AddMinutes(-3), Spid = 10, LoginName = "u",
    };

    private static MailOptions Opt(params string[] to) =>
        new() { Host = "smtp.example.invalid", From = "from@example.invalid", To = to };

    [Fact]
    public async Task Dispatch_failure_does_not_mark_notified_and_logs()
    {
        var store = new FakeStore();
        var d = new NotificationDispatcher(new FakeSender(true), store, Opt("a@example.invalid"), NullLogger<NotificationDispatcher>.Instance);
        await d.DispatchAsync([Inc(1), Inc(2)], Now, CancellationToken.None);
        Assert.Empty(store.Marked);
        Assert.Equal(2, store.Logs.Count);
        Assert.All(store.Logs, l => { Assert.False(l.Ok); Assert.Contains("smtp down", l.Error); });
    }

    [Fact]
    public async Task Dispatch_success_marks_notified_and_logs()
    {
        var store = new FakeStore();
        var sender = new FakeSender(false);
        var d = new NotificationDispatcher(sender, store, Opt("a@example.invalid", "b@example.invalid"), NullLogger<NotificationDispatcher>.Instance);
        await d.DispatchAsync([Inc(7)], Now, CancellationToken.None);
        Assert.Single(sender.Sent);
        Assert.Equal(2, sender.Sent[0].To.Count);
        Assert.Equal((7L, IncidentKind.Blocking, Now), store.Marked.Single());
        var log = store.Logs.Single();
        Assert.True(log.Ok);
        Assert.Equal("a@example.invalid, b@example.invalid", log.To);
    }

    [Fact]
    public async Task Dispatch_skips_when_no_recipients()
    {
        var store = new FakeStore();
        var sender = new FakeSender(false);
        var d = new NotificationDispatcher(sender, store, Opt(), NullLogger<NotificationDispatcher>.Instance);
        await d.DispatchAsync([Inc(1)], Now, CancellationToken.None);
        Assert.Empty(sender.Sent);
        Assert.Empty(store.Marked);
        Assert.Empty(store.Logs);
    }
}
