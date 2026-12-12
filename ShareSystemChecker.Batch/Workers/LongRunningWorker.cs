using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Notification;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>DMV を軽くポーリングし、監視対象 DB の長時間実行クエリをインシデントとして記録・通知する。</summary>
public sealed class LongRunningWorker(
    CheckerBootstrap bootstrap,
    CheckerRepository repo,
    LongRunningQuery query,
    IncidentTracker tracker,
    NotificationDispatcher dispatcher,
    IncidentGate gate,
    IOptions<MonitorOptions> monitor,
    ILogger<LongRunningWorker> log) : PeriodicWorker(bootstrap, log)
{
    protected override TimeSpan Interval => TimeSpan.FromSeconds(monitor.Value.LongRunningPollSeconds);

    protected override async Task RunCycleAsync(CancellationToken ct)
    {
        var m = monitor.Value;
        if (string.IsNullOrWhiteSpace(m.DatabaseName)) return; // 監視対象 DB が未設定

        var found = await query.FindAsync(m.DatabaseName, m.LongRunningMinutes, ct);
        var now = DateTime.UtcNow;
        var detections = found.Select(f => DetectionFactory.FromLongRunning(f.Session, f.ElapsedMs, now)).ToList();

        using (await gate.EnterAsync(ct))
        {
            var open = IncidentScope.ForLongRunning(await repo.GetOpenIncidentsAsync(ct));
            var result = tracker.Apply(open, detections, now);
            await repo.SaveAsync(result, ct);
            await dispatcher.DispatchAsync(result.ToNotify, now, ct);
        }

        if (detections.Count > 0)
            log.LogInformation("長時間実行中の要求を {Count} 件検出しました", detections.Count);
    }
}
