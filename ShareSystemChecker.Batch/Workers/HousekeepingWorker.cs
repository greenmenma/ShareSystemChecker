using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Options;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>1 分ごとに生存（ハートビート）を記録し、1 日 1 回、保持期間を過ぎた履歴を削除する。</summary>
public sealed class HousekeepingWorker(
    CheckerBootstrap bootstrap,
    CheckerRepository repo,
    IOptions<MonitorOptions> monitor,
    IOptions<MailOptions> mail,
    IOptions<AutoKillOptions> autoKill,
    IOptions<RetentionOptions> retention,
    ILogger<HousekeepingWorker> log) : PeriodicWorker(bootstrap, log)
{
    private static readonly string Version =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    private DateTime? _lastPurgeUtc;

    protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

    protected override async Task RunCycleAsync(CancellationToken ct)
    {
        // ハートビートと削除は互いに影響させない（片方の失敗で他方を止めない）
        try
        {
            var json = HeartbeatSettings.ToJson(monitor.Value, mail.Value, autoKill.Value);
            await repo.HeartbeatAsync(Environment.MachineName, Version, json, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "ハートビートの記録に失敗しました");
        }

        if (_lastPurgeUtc is null || DateTime.UtcNow - _lastPurgeUtc >= TimeSpan.FromDays(1))
        {
            var deleted = await repo.PurgeAsync(retention.Value.Days, ct);
            _lastPurgeUtc = DateTime.UtcNow;
            log.LogInformation("保持期間（{Days} 日）を過ぎた履歴を {Deleted} 行削除しました", retention.Value.Days, deleted);
        }
    }
}
