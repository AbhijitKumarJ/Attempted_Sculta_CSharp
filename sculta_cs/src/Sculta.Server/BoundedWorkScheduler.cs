using System;
using System.Threading;
using System.Threading.Tasks;

namespace Sculta.Server;

internal sealed class BoundedWorkScheduler : IDisposable
{
    private readonly SemaphoreSlim _workerGate;
    private readonly int _maxPending;
    private int _pendingCount;

    public int Workers { get; }
    public int MaxPending => _maxPending;

    public BoundedWorkScheduler(int workers, int maxQueuedJobs)
    {
        Workers = Math.Clamp(workers, 1, 64);
        _maxPending = Math.Max(Workers, maxQueuedJobs);
        _workerGate = new SemaphoreSlim(Workers, Workers);
    }

    public async Task<(bool Accepted, T? Result)> TryRunAsync<T>(
        Func<T> cpuWork,
        CancellationToken cancellationToken)
    {
        int current = Interlocked.Increment(ref _pendingCount);
        if (current > _maxPending)
        {
            Interlocked.Decrement(ref _pendingCount);
            return (false, default);
        }

        try
        {
            await _workerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                T value = await Task.Run(cpuWork, cancellationToken).ConfigureAwait(false);
                return (true, value);
            }
            finally
            {
                _workerGate.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _pendingCount);
        }
    }

    public void Dispose() => _workerGate.Dispose();
}

