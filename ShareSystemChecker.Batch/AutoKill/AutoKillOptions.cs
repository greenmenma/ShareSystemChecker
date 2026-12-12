namespace ShareSystemChecker.Batch.AutoKill;

/// <summary>自動切断の設定（appsettings の AutoKill セクション）。既定は無効。</summary>
public sealed class AutoKillOptions
{
    public bool Enabled { get; set; } = false;
    public int MinBlockedSeconds { get; set; } = 60;
    public string[] ExcludeLogins { get; set; } = [];
}
