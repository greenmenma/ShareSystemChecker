namespace ShareSystemChecker.Batch.Options;

/// <summary>監視の設定（appsettings の Monitor セクション）。</summary>
public sealed class MonitorOptions
{
    public string DatabaseName { get; set; } = "";
    public int XePollSeconds { get; set; } = 15;
    public int LongRunningPollSeconds { get; set; } = 60;
    public int LongRunningMinutes { get; set; } = 10;
    public int IncidentCloseMinutes { get; set; } = 5;
    /// <summary>blocked process threshold（秒）。Web が有効化時に設定する値で、Batch は表示用に持つ。</summary>
    public int BlockedProcessThresholdSeconds { get; set; } = 10;
}
