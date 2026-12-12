namespace ShareSystemChecker.Web.Server.Monitoring;

/// <summary>appsettings.json の Monitor セクション（Web 側）。</summary>
public sealed class WebMonitorOptions
{
    /// <summary>監視対象 DB 名。</summary>
    public string DatabaseName { get; set; } = "";

    /// <summary>［監視を有効化］で設定する blocked process threshold（秒）。</summary>
    public int BlockedProcessThresholdSeconds { get; set; } = 10;

    /// <summary>セッション一覧で長時間実行として強調表示する分数。</summary>
    public int LongRunningMinutes { get; set; } = 10;
}
