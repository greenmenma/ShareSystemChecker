using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Text;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Notification;

/// <summary>MailKit による SMTP 送信。</summary>
public sealed class SmtpMailSender(MailOptions o, ILogger<SmtpMailSender> log) : IMailSender
{
    public async Task SendAsync(IReadOnlyList<string> to, MailMessageData msg, CancellationToken ct)
    {
        var m = new MimeMessage();
        m.From.Add(MailboxAddress.Parse(o.From));
        foreach (var t in to) m.To.Add(MailboxAddress.Parse(t));
        m.Subject = msg.Subject;
        m.Body = new TextPart(TextFormat.Plain) { Text = msg.Body };

        using var client = new SmtpClient { Timeout = 30_000 };
        await client.ConnectAsync(o.Host, o.Port,
            o.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
        if (!string.IsNullOrEmpty(o.UserName))
            await client.AuthenticateAsync(o.UserName, o.Password ?? "", ct);
        await client.SendAsync(m, ct);
        // 送信後の切断失敗でメールを失敗扱いにしない（重複送信の防止）
        try { await client.DisconnectAsync(true, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { log.LogWarning(ex, "SMTP の切断に失敗しました（送信は完了済み）"); }
    }
}
