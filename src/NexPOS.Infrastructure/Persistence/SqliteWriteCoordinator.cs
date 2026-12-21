using NexPOS.Application.Abstractions;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 进程内单实例写串行协调器：串行化写事务进入临界区，防止并发读升写导致 SQLITE_BUSY。
/// </summary>
public sealed class SqliteWriteCoordinator : IWriteCoordinator, IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<T> ExecuteWriteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _semaphore.WaitAsync(ct);
        try
        {
            return await action(ct);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task ExecuteWriteAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _semaphore.WaitAsync(ct);
        try
        {
            await action(ct);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public void Dispose()
    {
        _semaphore.Dispose();
    }
}
