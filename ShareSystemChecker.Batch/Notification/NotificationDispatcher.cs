using Microsoft.Extensions.Logging;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Notification;

/// <summary>通知対象のインシデントをメール送信し、結果を記録する。</summary>
public sealed class NotificationDispatcher(IMailSender sender, INotificationStore store, MailOptions o,
    ILogger<NotificationDispatcher> log)
{
    /// <summary>成功時のみ MarkNotified。失敗は MailLog に記録して例外を投げない（キャンセルを除く）。</summary>
    public async Task DispatchAsync(IReadOnlyList<Incident> toNotify, DateTime nowUtc, CancellationToken ct)
    {
        if (toNotify.Count == 0) return;
        var to = o.To.Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
        if (to.Length == 0 || string.IsNullOrWhiteSpace(o.Host))
        {
            // 未通知のままにして、設定後に送れるようにする
            log.LogWarning("メール設定（Host/To）が未設定のため通知をスキップします。対象 {Count} 件", toNotify.Count);
            return;
        }
        var toText = string.Join(", ", to);
        foreach (var inc in toNotify)
        {
            ct.ThrowIfCancellationRequested();
            var msg = MailComposer.Compose(inc, o, nowUtc);
            try
            {
                await sender.SendAsync(to, msg, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "メール送信に失敗しました。incident {Id}", inc.Id);
                await TryLogAsync(inc.Id, toText, msg.Subject, false, ex.Message, ct);
                continue;
            }
            try
            {
                await store.MarkNotifiedAsync(inc.Id, inc.Kind, nowUtc, ct);
                await store.AddMailLogAsync(inc.Id, toText, msg.Subject, true, null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "通知結果の記録に失敗しました。incident {Id}", inc.Id);
            }
        }
    }

    private async Task TryLogAsync(long id, string to, string subject, bool ok, string? error, CancellationToken ct)
    {
        try { await store.AddMailLogAsync(id, to, subject, ok, error, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { log.LogWarning(ex, "MailLog の記録に失敗しました。incident {Id}", id); }
    }
}
