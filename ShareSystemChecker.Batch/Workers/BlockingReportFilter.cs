using ShareSystemChecker.Batch.Detection;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>読み込んだ blocked_process_report から、今回処理すべきものだけを選ぶ（純粋ロジック）。</summary>
public static class BlockingReportFilter
{
    /// <summary>
    /// 監視対象 DB のレポートで、処理済みの最大イベント時刻より新しいものだけを返す。
    /// 先頭から読み直したときに同じイベントを chk.BlockingEvent へ二重登録しないため。
    /// </summary>
    public static IReadOnlyList<BlockedProcessReport> SelectNew(IReadOnlyList<BlockedProcessReport> reports,
        int databaseId, DateTime? lastEventTimeUtc) =>
        reports.Where(r => r.DatabaseId == databaseId && (lastEventTimeUtc is null || r.EventTimeUtc > lastEventTimeUtc))
            .ToList();
}
