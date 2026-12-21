namespace NexPOS.Application.Abstractions;

/// <summary>
/// 应用层写事务串行协调器：避免 SQLite 并发写锁升级导致 SQLITE_BUSY。
/// </summary>
public interface IWriteCoordinator
{
    Task<T> ExecuteWriteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default);
    Task ExecuteWriteAsync(Func<CancellationToken, Task> action, CancellationToken ct = default);
}
