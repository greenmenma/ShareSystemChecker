using ShareSystemChecker.Batch.Incidents;

namespace ShareSystemChecker.Batch.Options;

/// <summary>メール通知の設定（appsettings の Mail セクション）。</summary>
public sealed class MailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 25;
    public bool UseStartTls { get; set; }
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "";
    public string[] To { get; set; } = [];
    public int SuppressMinutes { get; set; } = 30;
    public IncidentKind[] NotifyKinds { get; set; } =
        [IncidentKind.LongRunning, IncidentKind.Blocking, IncidentKind.UpdateBlocked];
    public string? ScreenUrl { get; set; }
}
