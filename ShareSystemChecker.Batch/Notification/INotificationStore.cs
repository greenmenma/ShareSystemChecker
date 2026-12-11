using ShareSystemChecker.Batch.Incidents;

namespace ShareSystemChecker.Batch.Notification;

/// <summary>通知結果の保存先（CheckerRepository が実装。テストで差し替える）。</summary>
public interface INotificationStore
{
    /// <summary>通知を送ったことを記録する（送信成功後に呼ぶ）。</summary>
    Task MarkNotifiedAsync(long incidentId, IncidentKind kind, DateTime atUtc, CancellationToken ct);

    Task AddMailLogAsync(long incidentId, string to, string subject, bool ok, string? error, CancellationToken ct);
}
