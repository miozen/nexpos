namespace NexPOS.Desktop.Shell;

/// <summary>
/// 进程级单实例系统互斥锁：阻止双开争抢 SQLite 与收银外设。
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private Mutex? _mutex;
    private bool _ownsMutex;

    public bool IsAcquired => _ownsMutex;
    public string MutexName { get; private set; } = string.Empty;

    public static SingleInstanceGuard TryAcquire(string mutexName)
    {
        var guard = new SingleInstanceGuard
        {
            MutexName = mutexName
        };

        var mutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return guard;
        }

        guard._mutex = mutex;
        guard._ownsMutex = true;
        return guard;
    }

    public void Dispose()
    {
        if (_mutex is null)
        {
            return;
        }

        try
        {
            if (_ownsMutex)
            {
                _mutex.ReleaseMutex();
                _ownsMutex = false;
            }
        }
        catch (ApplicationException)
        {
            // 已释放或非创建线程退出时的保护
        }
        finally
        {
            _mutex.Dispose();
            _mutex = null;
        }
    }
}
