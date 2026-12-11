namespace ShareSystemChecker.Batch.Notification;

/// <summary>メールの件名と本文。</summary>
public sealed record MailMessageData(string Subject, string Body);

/// <summary>メール送信の抽象（テストで差し替える）。</summary>
public interface IMailSender
{
    Task SendAsync(IReadOnlyList<string> to, MailMessageData msg, CancellationToken ct);
}
