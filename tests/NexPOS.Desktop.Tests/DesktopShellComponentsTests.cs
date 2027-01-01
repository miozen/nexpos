using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexPOS.Desktop.Pos;
using NexPOS.Desktop.Scheduling;
using NexPOS.Desktop.Shell;
using Xunit;

namespace NexPOS.Desktop.Tests;

public sealed class DesktopShellComponentsTests
{
    [Fact]
    public void SingleInstanceGuard_BlocksSecondAcquireUntilReleased()
    {
        var mutexName = $@"Local\NexPOS.Test.{Guid.NewGuid():N}";

        using (var first = SingleInstanceGuard.TryAcquire(mutexName))
        {
            Assert.True(first.IsAcquired);

            using var second = SingleInstanceGuard.TryAcquire(mutexName);
            Assert.False(second.IsAcquired);
        }

        using var afterDispose = SingleInstanceGuard.TryAcquire(mutexName);
        Assert.True(afterDispose.IsAcquired);
    }

    [Fact]
    public void AppVersionInfo_FormatsStableDevAndFallbackVersionsCleanly()
    {
        var stable = AppVersionInfo.Format("1.0.1+c63d21d", new Version(1, 0, 1, 0));
        Assert.Equal("v1.0.1", stable.Badge);
        Assert.Equal("NexPOS v1.0.1+c63d21d", stable.FullText);

        var dev = AppVersionInfo.Format("1.0.2-dev.15+abc1234", new Version(1, 0, 2, 0));
        Assert.Equal("v1.0.2-dev", dev.Badge);
        Assert.Equal("NexPOS v1.0.2-dev.15+abc1234", dev.FullText);

        var fallback = AppVersionInfo.Format(null, new Version(1, 0, 0, 0));
        Assert.Equal("v1.0.0", fallback.Badge);
        Assert.Equal("NexPOS v1.0.0", fallback.FullText);
    }

    [Fact]
    public void PosDisplayState_UpdatesCustomerGreeting_WhenStoreNameChanges()
    {
        var state = new PosDisplayState();
        var changedProps = new List<string>();
        state.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changedProps.Add(args.PropertyName);
            }
        };

        state.StoreName = "万象旗舰店";

        Assert.Equal("欢迎光临 万象旗舰店", state.CustomerGreeting);
        Assert.Contains(nameof(PosDisplayState.StoreName), changedProps);
        Assert.Contains(nameof(PosDisplayState.CustomerGreeting), changedProps);
    }

    [Fact]
    public void MonitorLayoutService_HandlesSingleAndDualMonitorTopologies()
    {
        var single = new[]
        {
            new MonitorBounds(@"\\.\DISPLAY1", true, 0, 0, 1920, 1080)
        };
        Assert.Null(MonitorLayoutService.SelectSecondaryMonitor(single));
        Assert.Contains("单屏安全降级", MonitorLayoutService.BuildTopologySummary(single));

        var dual = new[]
        {
            new MonitorBounds(@"\\.\DISPLAY1", true, 0, 0, 1920, 1080),
            new MonitorBounds(@"\\.\DISPLAY2", false, 1920, 0, 1024, 768)
        };
        var secondary = MonitorLayoutService.SelectSecondaryMonitor(dual);
        Assert.NotNull(secondary);
        Assert.Equal(@"\\.\DISPLAY2", secondary!.DeviceName);
        Assert.Contains("副屏已定位", MonitorLayoutService.BuildTopologySummary(dual));
    }

    [Fact]
    public async Task BackgroundSchedulerService_StopAsync_DoesNotPostBackToBlockedUiContext()
    {
        await using var scheduler = new BackgroundSchedulerService(
            TimeSpan.FromMilliseconds(30),
            _ => Task.CompletedTask,
            NullLogger<BackgroundSchedulerService>.Instance);
        scheduler.Start();
        await Task.Delay(60);

        var countingContext = new CountingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(countingContext);
#pragma warning disable xUnit1031 // 本用例专门验证 UI 线程同步等待 StopAsync 不死锁
            scheduler.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
#pragma warning restore xUnit1031
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Equal(0, countingContext.PostCount);
        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task ServiceProvider_Dispose_DoesNotThrow_WhenOnlySchedulerIsRegistered()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new BackgroundSchedulerService(
            TimeSpan.FromMilliseconds(30),
            _ => Task.CompletedTask,
            NullLogger<BackgroundSchedulerService>.Instance));

        var provider = services.BuildServiceProvider();
        var scheduler = provider.GetRequiredService<BackgroundSchedulerService>();
        scheduler.Start();
        await Task.Delay(60);

        provider.Dispose();

        Assert.False(scheduler.IsRunning);
    }

    private sealed class CountingSynchronizationContext : SynchronizationContext
    {
        private int _postCount;

        public int PostCount => Volatile.Read(ref _postCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }

    [Fact]
    public async Task BackgroundSchedulerService_RunsTicksAndStopsGracefully()
    {
        var ticks = 0;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var scheduler = new BackgroundSchedulerService(
            TimeSpan.FromMilliseconds(30),
            _ =>
            {
                if (Interlocked.Increment(ref ticks) >= 2)
                {
                    tcs.TrySetResult();
                }
                return Task.CompletedTask;
            },
            NullLogger<BackgroundSchedulerService>.Instance);

        scheduler.Start();
        Assert.True(scheduler.IsRunning);

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(tcs.Task, completed);

        await scheduler.StopAsync(TimeSpan.FromSeconds(2));
        Assert.False(scheduler.IsRunning);
        Assert.True(ticks >= 2);
    }
}
