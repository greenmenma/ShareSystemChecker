namespace ShareSystemChecker.Batch.Options;

/// <summary>履歴の保持期間（appsettings の Retention セクション）。</summary>
public sealed class RetentionOptions
{
    public int Days { get; set; } = 180;
}
