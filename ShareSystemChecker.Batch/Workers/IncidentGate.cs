namespace ShareSystemChecker.Batch.Workers;

/// <summary>インシデントの Apply／Save を両ワーカーで直列化するためのゲート。</summary>
public sealed class IncidentGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _semaphore.WaitAsync(ct);
        return new Releaser(_semaphore);
    }

    private sealed class Releaser(SemaphoreSlim s) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) s.Release();
        }
    }
}
