using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.CloudSync;
using NexPOS.Desktop.Pos;
using NexPOS.Desktop.Scheduling;
using NexPOS.Infrastructure.DependencyInjection;

namespace NexPOS.Desktop.Shell;

public sealed record DesktopLaunchOptions(
    string? ExplicitDataDirectory,
    string? SmokeReportPath,
    int SmokeHoldMs,
    string? CaptureR30Directory,
    string MutexName,
    int HeartbeatIntervalSeconds,
    WanxiangStorageOptions Storage,
    LogLevel MinimumLogLevel,
    bool SeedUatDemoData = false);

/// <summary>
/// 桌面端配置解析与 DI 组合根：支持命令行 --data-dir / 环境变量 / appsettings.json 优先级隔离。
/// </summary>
public static class DesktopCompositionRoot
{
    public static DesktopLaunchOptions BuildLaunchOptions(
        string[] args,
        string? baseDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        var getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var contentRoot = baseDirectory ?? AppContext.BaseDirectory;

        var config = new ConfigurationBuilder()
            .SetBasePath(contentRoot)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .Build();

        var cliDataDir = ReadArgValue(args, "--data-dir");
        var smokeOut = ReadArgValue(args, "--smoke-exit");
        var smokeHoldRaw = ReadArgValue(args, "--smoke-hold-ms");
        var smokeHoldMs = int.TryParse(smokeHoldRaw, out var parsedHold) && parsedHold > 0 ? parsedHold : 0;
        var captureR30Dir = ReadArgValue(args, "--capture-r30");
        var seedUatDemoData = args.Any(a => string.Equals(a, "--seed-uat", StringComparison.OrdinalIgnoreCase));

        var configEnv = FirstNonEmpty(config["NexPOS:Environment"], config["WanxiangPOS:Environment"]);
        var envName = FirstNonEmpty(
            getEnv("NEXPOS_ENVIRONMENT"),
            getEnv("WANXIANG_ENVIRONMENT"),
            getEnv("DOTNET_ENVIRONMENT"),
            configEnv,
            DefaultBuildEnvironment());

        var explicitDataDir = FirstNonEmpty(
            cliDataDir,
            getEnv("NEXPOS_DATA_DIR"),
            getEnv("WANXIANG_DATA_DIR"),
            config["NexPOS:Storage:ExplicitDataDirectory"],
            config["WanxiangPOS:Storage:ExplicitDataDirectory"]);

        var nexposDataRoot = FirstNonEmpty(
            getEnv("NEXPOS_DATA_ROOT"),
            getEnv("WANXIANG_DATA_ROOT"));

        var storage = WanxiangStorageOptions.Resolve(
            explicitDataDir: explicitDataDir,
            wanxiangDataRootEnv: nexposDataRoot,
            environmentName: envName,
            appBaseDirectory: contentRoot);

        var mutexName = FirstNonEmpty(
            ReadArgValue(args, "--mutex-name"),
            config["NexPOS:SingleInstance:MutexName"],
            config["WanxiangPOS:SingleInstance:MutexName"],
            @"Local\NexPOS.SingleInstance")!;

        var heartbeatSeconds = 60;
        var rawHeartbeat = FirstNonEmpty(
            config["NexPOS:Scheduling:HeartbeatIntervalSeconds"],
            config["WanxiangPOS:Scheduling:HeartbeatIntervalSeconds"]);
        if (int.TryParse(rawHeartbeat, out var parsedSeconds) &&
            parsedSeconds > 0)
        {
            heartbeatSeconds = parsedSeconds;
        }

        var minLevel = LogLevel.Information;
        var rawMinLevel = FirstNonEmpty(
            config["NexPOS:Logging:MinimumLevel"],
            config["WanxiangPOS:Logging:MinimumLevel"]);
        if (Enum.TryParse<LogLevel>(rawMinLevel, ignoreCase: true, out var parsedLevel))
        {
            minLevel = parsedLevel;
        }

        return new DesktopLaunchOptions(
            ExplicitDataDirectory: explicitDataDir,
            SmokeReportPath: smokeOut,
            SmokeHoldMs: smokeHoldMs,
            CaptureR30Directory: captureR30Dir,
            MutexName: mutexName,
            HeartbeatIntervalSeconds: heartbeatSeconds,
            Storage: storage,
            MinimumLogLevel: minLevel,
            SeedUatDemoData: seedUatDemoData);
    }

    public static ServiceProvider BuildServiceProvider(DesktopLaunchOptions options)
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddWanxiangInfrastructure(options.Storage, options.MinimumLogLevel);
        services.AddSingleton<PosDisplayState>();
        services.AddSingleton<ReceiptPrintCoordinator>();
        services.AddSingleton(new SuspendedCartStore(options.Storage.DataDirectory));
        services.AddSingleton(sp =>
        {
            var state = sp.GetRequiredService<PosDisplayState>();
            var cloudSync = sp.GetRequiredService<MemberCloudSyncService>();
            var cloudBackup = sp.GetRequiredService<Application.System.CloudBackupService>();
            var inventory = sp.GetRequiredService<Application.Inventory.InventoryManagementService>();
            var logger = sp.GetRequiredService<ILogger<BackgroundSchedulerService>>();
            var lastTurnoverRefreshUtc = DateTime.MinValue;
            return new BackgroundSchedulerService(
                TimeSpan.FromSeconds(options.HeartbeatIntervalSeconds),
                async ct =>
                {
                    state.SchedulerTickCount++;
                    state.LastHeartbeatText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    try
                    {
                        await cloudSync.DispatchBackgroundAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // 正常退出
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "NexPos云同步后台周期调度执行失败，将在下个周期自动重试。");
                    }

                    // D-046: 每日定时自动加密全库云备份（断网或失败不影响收银台）
                    try
                    {
                        await cloudBackup.TryRunScheduledBackupAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // 正常退出
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "自动云端全库备份执行失败，将在后续周期重试。");
                    }

                    // DEF-008 / DEF-031: 每 5 分钟定时刷新今日周转预警快照（对齐旧版 GmsTurnoverSnapshotRefreshTask）
                    if ((DateTime.UtcNow - lastTurnoverRefreshUtc).TotalMinutes >= 5)
                    {
                        try
                        {
                            await inventory.RefreshTodayTurnoverSnapshotAsync(ct).ConfigureAwait(false);
                            lastTurnoverRefreshUtc = DateTime.UtcNow;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            // 正常退出
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "周转预警快照定时刷新失败，将在下个周期重试。");
                        }
                    }
                },
                logger);
        });

        return services.BuildServiceProvider();
    }

    private static string DefaultBuildEnvironment()
    {
#if DEBUG
        return "Development";
#else
        return "Production";
#endif
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    private static string? ReadArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
