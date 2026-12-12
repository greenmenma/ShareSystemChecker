using Microsoft.Extensions.Logging;
using ShareSystemChecker.Batch.Data;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.Workers;

/// <summary>
/// 専用 DB のスキーマを起動時に整える（Web は行わない）。失敗してもサービスは落とさず、1 分後に再試行する。
/// 各ワーカーは周期の先頭で <see cref="WaitReadyAsync"/> を呼び、準備ができるまで待つ。
/// </summary>
public sealed class CheckerBootstrap(string checkerConnectionString, ILogger<CheckerBootstrap> log)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile bool _ready;

    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromMinutes(1);

    public async Task WaitReadyAsync(CancellationToken ct)
    {
        if (_ready) return;
        await _lock.WaitAsync(ct);
        try
        {
            while (!_ready)
            {
                try
                {
                    await using var conn = await BatchConnection.OpenAsync(
                        BatchConnection.WithApplicationName(checkerConnectionString), ct);
                    await CheckerSchema.EnsureAsync(conn, ct);
                    _ready = true;
                    log.LogInformation("専用 DB のスキーマを確認しました");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "専用 DB のスキーマ確認に失敗しました。{Interval} 後に再試行します", RetryInterval);
                    await Task.Delay(RetryInterval, ct);
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }
}
