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
    /// <summary>設定値。未設定（null か空）なら <see cref="EffectiveNotifyKinds"/> が 3 区分すべてになる。
    /// 配列バインドは既定値に追記してしまうため、既定値はここに持たない。</summary>
    public IncidentKind[]? NotifyKinds { get; set; }

    /// <summary>実際に通知する区分。</summary>
    public IncidentKind[] EffectiveNotifyKinds =>
        NotifyKinds is { Length: > 0 }
            ? NotifyKinds
            : [IncidentKind.LongRunning, IncidentKind.Blocking, IncidentKind.UpdateBlocked];
    public string? ScreenUrl { get; set; }
}
