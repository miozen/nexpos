using Microsoft.Extensions.Logging;

namespace NexPOS.Desktop.Scheduling;

/// <summary>
/// 进程内基于 PeriodicTimer 的后台调度骨架：后续用于 Outbox 分发、自动热备与快照刷新，支持安全取消并等待收尾。
/// </summary>
public sealed class BackgroundSchedulerService : IAsyncDisposable, IDisposable
{
    private readonly TimeSpan _interval;
    private readonly Func<CancellationToken, Task> _onTickAsync;
    private readonly ILogger<BackgroundSchedulerService> _logger;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public BackgroundSchedulerService(
        TimeSpan interval,
        Func<CancellationToken, Task> onTickAsync,
        ILogger<BackgroundSchedulerService> logger)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "调度周期必须大于 0。");
        }

        _interval = interval;
        _onTickAsync = onTickAsync;
        _logger = logger;
    }

    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
        _logger.LogInformation("后台周期调度器已启动，周期={IntervalSeconds}s。", _interval.TotalSeconds);
    }

    public async Task StopAsync(TimeSpan? waitTimeout = null)
    {
        if (_cts is null)
        {
            return;
        }

        // OnExit 在 UI 线程同步等待本方法，避免 await 捕获 UI SynchronizationContext 后
        // 将续体排回被阻塞的 UI 线程，造成 StopAsync 等待自身线程完成。
        await _cts.CancelAsync().ConfigureAwait(false);

        if (_loopTask is not null)
        {
            var timeout = waitTimeout ?? TimeSpan.FromSeconds(5);
            await Task.WhenAny(_loopTask, Task.Delay(timeout)).ConfigureAwait(false);
        }

        _cts.Dispose();
        _cts = null;
        _loopTask = null;
        _logger.LogInformation("后台周期调度器已安全停止。");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await _onTickAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "后台调度器执行心跳任务时发生未处理异常。");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 正常取消退出
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 兼容同步释放容器（如 WPF OnExit）：在线程池上等待 StopAsync，避免捕获 UI 同步上下文。
    /// </summary>
    public void Dispose()
    {
        if (_cts is null)
        {
            return;
        }

        Task.Run(() => StopAsync()).GetAwaiter().GetResult();
    }
}
