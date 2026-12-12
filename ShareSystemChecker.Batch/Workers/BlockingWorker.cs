using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>拡張イベントファイルの blocked_process_report を読み、ブロッキングのインシデントを記録・通知する。</summary>
public sealed class BlockingWorker(
    CheckerBootstrap bootstrap,
    CheckerRepository repo,
    XeFileReader xeReader,
    IncidentTracker tracker,
    NotificationDispatcher dispatcher,
    AutoKillExecutor autoKill,
    IncidentGate gate,
    IOptions<MonitorOptions> monitor,
    IOptions<AutoKillOptions> autoKillOptions,
    ILogger<BlockingWorker> log) : PeriodicWorker(bootstrap, log)
{
    // 処理済みの最大イベント時刻（先頭から読み直しても二重登録しないため）。初回に DB から復元する
    private DateTime? _lastEventTimeUtc;
    private bool _lastEventTimeLoaded;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(monitor.Value.XePollSeconds);

    protected override async Task RunCycleAsync(CancellationToken ct)
    {
        var setting = await repo.GetMonitorSettingAsync(ct);
        if (setting is null) return; // 監視が一度も有効化されていない

        if (!_lastEventTimeLoaded)
        {
            _lastEventTimeUtc = await repo.GetLastBlockingEventTimeAsync(ct);
            _lastEventTimeLoaded = true;
        }

        var (lastFile, lastOffset) = await repo.GetXeReadStateAsync(ct);
        var read = await xeReader.ReadAsync(setting.XeFilePath, lastFile, lastOffset, ct);

        var parsed = read.EventXmls
            .Select(BlockedProcessReportParser.Parse)
            .OfType<BlockedProcessReport>()
            .ToList();
        var fresh = BlockingReportFilter.SelectNew(parsed, setting.DatabaseId, _lastEventTimeUtc);
        var detections = BlockingChainBuilder.Build(fresh).Select(DetectionFactory.FromChain).ToList();

        var now = DateTime.UtcNow;
        using (await gate.EnterAsync(ct))
        {
            var open = IncidentScope.ForBlocking(await repo.GetOpenIncidentsAsync(ct));
            // 検出がなくても Apply する（一定時間見えなくなったインシデントを終了させるため）
            var result = tracker.Apply(open, detections, now);
            await repo.SaveAsync(result, ct);

            var idByKey = result.Upserts.Where(i => i.Id != 0).ToDictionary(i => i.IncidentKey, i => i.Id);
            await repo.AddBlockingEventsAsync(fresh, idByKey, ct);
            // 生イベントを保存できた時点で処理済み時刻を進める（再読込時の二重登録を防ぐ）
            if (fresh.Count > 0) _lastEventTimeUtc = fresh.Max(r => r.EventTimeUtc);

            await dispatcher.DispatchAsync(result.ToNotify, now, ct);
        }

        // 自動切断（有効時のみ）。ゲートの外で行い、長時間実行ワーカーを待たせない
        if (autoKillOptions.Value.Enabled)
            await autoKill.RunAsync(await repo.GetOpenIncidentsAsync(ct), now, ct);

        // 保存まで成功してから読み取り位置を進める（失敗時は次周期で同じ範囲を読み直す）
        if (read.LastFile is not null && read.LastOffset is not null
            && (read.LastFile != lastFile || read.LastOffset != lastOffset))
            await repo.SetXeReadStateAsync(read.LastFile, read.LastOffset.Value, ct);

        if (fresh.Count > 0)
            log.LogInformation("blocked_process_report を {Count} 件処理しました（検出 {Detections} 件）", fresh.Count, detections.Count);
    }
}
