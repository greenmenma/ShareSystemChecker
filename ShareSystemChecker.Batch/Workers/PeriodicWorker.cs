using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>
/// 一定周期で 1 サイクルを実行する基底。最初のサイクルはすぐ実行し、各サイクルの例外はログに出して次周期へ進む
/// （ワーカーは止めない）。キャンセルされたら静かに終了する。
/// </summary>
public abstract class PeriodicWorker(CheckerBootstrap bootstrap, ILogger log) : BackgroundService
{
    protected abstract TimeSpan Interval { get; }

    protected abstract Task RunCycleAsync(CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await bootstrap.WaitReadyAsync(stoppingToken);
            using var timer = new PeriodicTimer(Interval < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : Interval);
            do
            {
                try
                {
                    await RunCycleAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "{Worker} の周期処理でエラーが発生しました。次の周期で再試行します", GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 停止要求による終了
        }
    }
}
