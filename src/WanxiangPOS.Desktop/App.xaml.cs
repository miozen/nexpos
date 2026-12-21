using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.Members;
using WanxiangPOS.Application.System;
using WanxiangPOS.Desktop.Pos;
using WanxiangPOS.Desktop.Scheduling;
using WanxiangPOS.Desktop.Shell;

namespace WanxiangPOS.Desktop;

public partial class App : System.Windows.Application
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private SingleInstanceGuard? _singleInstanceGuard;
    private ServiceProvider? _serviceProvider;
    private BackgroundSchedulerService? _scheduler;
    private MainWindow? _mainWindow;
    private LoginWindow? _loginWindow;
    private CustomerDisplayWindow? _customerWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DesktopLaunchOptions launchOptions;
        try
        {
            launchOptions = DesktopCompositionRoot.BuildLaunchOptions(e.Args);
        }
        catch (Exception ex)
        {
            ShowFatalErrorAndExit("配置初始化失败", ex.Message, smokeReportPath: null, exitCode: 1);
            return;
        }

        _singleInstanceGuard = SingleInstanceGuard.TryAcquire(launchOptions.MutexName);
        if (!_singleInstanceGuard.IsAcquired)
        {
            if (!string.IsNullOrWhiteSpace(launchOptions.SmokeReportPath))
            {
                WriteSmokeReport(launchOptions.SmokeReportPath, new
                {
                    BlockedBySingleInstance = true,
                    launchOptions.MutexName,
                    Timestamp = DateTimeOffset.Now.ToString("O")
                });
                Shutdown(2);
                return;
            }

            System.Windows.MessageBox.Show(
                "万象收银系统已在运行中，请勿重复启动。",
                "万象收银系统",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown(2);
            return;
        }

        try
        {
            _serviceProvider = DesktopCompositionRoot.BuildServiceProvider(launchOptions);
            var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
            logger.LogInformation("万象收银系统启动中。Env={Env}, DataDir={DataDir}",
                launchOptions.Storage.EnvironmentName,
                launchOptions.Storage.DataDirectory);

            var startupService = _serviceProvider.GetRequiredService<StartupRuntimeService>();
            var summary = await startupService.InitializeRuntimeAsync();

            var displayState = _serviceProvider.GetRequiredService<PosDisplayState>();
            displayState.StoreName = summary.StoreProfile.StoreName;
            displayState.StoreCode = summary.StoreProfile.StoreCode;
            displayState.EnvironmentName = launchOptions.Storage.EnvironmentName;
            displayState.DatabasePath = summary.DatabaseInit.DatabasePath;
            displayState.BackupDirectory = launchOptions.Storage.BackupDirectory;
            displayState.LogsDirectory = launchOptions.Storage.LogsDirectory;
            displayState.JournalMode = summary.DatabaseInit.JournalMode;
            displayState.SynchronousMode = summary.DatabaseInit.SynchronousMode;
            displayState.CurrentMigration = summary.DatabaseInit.CurrentMigration;
            displayState.StatusBanner = summary.WasInterruptedRestoreRecovered
                ? "已从上次中断恢复回退并就绪"
                : "数据库与运行底座就绪";

            // D-027 #6：客显配置四项在启动时载入（welcomeText 驱动 STANDBY 欢迎语）。
            var displayConfig = await _serviceProvider
                .GetRequiredService<CustomerDisplayConfigService>().GetForDisplayAsync();
            displayState.WelcomeText = displayConfig.WelcomeText;
            displayState.PromoThresholdText = displayConfig.PromoThreshold;

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            _scheduler = _serviceProvider.GetRequiredService<BackgroundSchedulerService>();
            _scheduler.Start();

            var smokeMode = !string.IsNullOrWhiteSpace(launchOptions.SmokeReportPath);
            if (smokeMode)
            {
                _mainWindow = BuildMainWindow();
                MainWindow = _mainWindow;
                _mainWindow.Show();
                RefreshCustomerDisplayWindow();
            }
            else
            {
                ShowLoginWindow();
            }

            if (smokeMode)
            {
                if (launchOptions.SmokeHoldMs > 0)
                {
                    await Task.Delay(launchOptions.SmokeHoldMs);
                }

                var monitors = MonitorLayoutService.GetMonitors();
                WriteSmokeReport(launchOptions.SmokeReportPath!, new
                {
                    BlockedBySingleInstance = false,
                    StartedAt = DateTimeOffset.Now.ToString("O"),
                    launchOptions.Storage.EnvironmentName,
                    launchOptions.Storage.DataDirectory,
                    launchOptions.Storage.DatabasePath,
                    launchOptions.Storage.BackupDirectory,
                    launchOptions.Storage.LogsDirectory,
                    summary.StoreProfile.StoreCode,
                    summary.StoreProfile.StoreName,
                    summary.WasStoreProfileBootstrapped,
                    summary.WasInterruptedRestoreRecovered,
                    AdminRoleCreated = summary.IdentityBootstrap.AdminRoleCreated,
                    AdminUserCreated = summary.IdentityBootstrap.AdminUserCreated,
                    summary.DatabaseInit.JournalMode,
                    summary.DatabaseInit.SynchronousMode,
                    summary.DatabaseInit.CurrentMigration,
                    MonitorCount = monitors.Count,
                    HasSecondaryDisplay = displayState.HasSecondaryDisplay,
                    SchedulerRunning = _scheduler.IsRunning
                });

                Shutdown(0);
            }
        }
        catch (Exception ex)
        {
            ShowFatalErrorAndExit("系统启动初始化失败", ex.Message, launchOptions.SmokeReportPath, exitCode: 1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        try
        {
            if (_scheduler is not null)
            {
                _scheduler.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }

            if (_customerWindow is not null && _customerWindow.IsLoaded)
            {
                _customerWindow.Close();
            }

            SqliteConnection.ClearAllPools();
            _serviceProvider?.Dispose();
        }
        finally
        {
            _singleInstanceGuard?.Dispose();
        }

        base.OnExit(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(RefreshCustomerDisplayWindow);
    }

    private void RefreshCustomerDisplayWindow()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        var displayState = _serviceProvider.GetRequiredService<PosDisplayState>();
        var monitors = MonitorLayoutService.GetMonitors();
        var secondary = MonitorLayoutService.SelectSecondaryMonitor(monitors);
        displayState.HasSecondaryDisplay = secondary is not null;
        displayState.DisplayTopologySummary = MonitorLayoutService.BuildTopologySummary(monitors);

        if (secondary is not null)
        {
            EnsureCustomerWindowOnMonitor(displayState, secondary);
        }
        else if (_customerWindow is not null && !_customerWindow.IsManualPreview)
        {
            _customerWindow.Close();
            _customerWindow = null;
            displayState.IsManualPreviewOpen = false;
        }
    }

    private void ToggleCustomerDisplayPreview()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        var displayState = _serviceProvider.GetRequiredService<PosDisplayState>();
        if (_customerWindow is not null)
        {
            _customerWindow.Close();
            _customerWindow = null;
            displayState.IsManualPreviewOpen = false;
            return;
        }

        var monitors = MonitorLayoutService.GetMonitors();
        var secondary = MonitorLayoutService.SelectSecondaryMonitor(monitors);
        if (secondary is not null)
        {
            EnsureCustomerWindowOnMonitor(displayState, secondary);
            return;
        }

        _customerWindow = new CustomerDisplayWindow(displayState, isManualPreview: true)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 680,
            Height = 440
        };
        _customerWindow.Closed += (_, _) =>
        {
            _customerWindow = null;
            displayState.IsManualPreviewOpen = false;
        };
        displayState.IsManualPreviewOpen = true;
        _customerWindow.Show();
    }

    private void EnsureCustomerWindowOnMonitor(PosDisplayState displayState, MonitorBounds target)
    {
        if (_customerWindow is null)
        {
            _customerWindow = new CustomerDisplayWindow(displayState, isManualPreview: false);
            _customerWindow.Closed += (_, _) =>
            {
                _customerWindow = null;
                displayState.IsManualPreviewOpen = false;
            };
        }

        _customerWindow.WindowState = WindowState.Normal;
        _customerWindow.WindowStyle = WindowStyle.None;
        _customerWindow.ResizeMode = ResizeMode.NoResize;
        _customerWindow.Topmost = true;

        if (!_customerWindow.IsVisible)
        {
            _customerWindow.Left = target.LeftPx;
            _customerWindow.Top = target.TopPx;
            _customerWindow.Show();
        }

        var source = PresentationSource.FromVisual(_customerWindow);
        var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = transform.Transform(new Point(target.LeftPx, target.TopPx));
        var bottomRight = transform.Transform(new Point(target.LeftPx + target.WidthPx, target.TopPx + target.HeightPx));

        _customerWindow.Left = topLeft.X;
        _customerWindow.Top = topLeft.Y;
        _customerWindow.Width = Math.Max(320, bottomRight.X - topLeft.X);
        _customerWindow.Height = Math.Max(240, bottomRight.Y - topLeft.Y);
        displayState.IsManualPreviewOpen = true;
    }

    private MainWindow BuildMainWindow()
    {
        if (_serviceProvider is null)
        {
            throw new InvalidOperationException("服务容器尚未初始化。");
        }

        return new MainWindow(
            _serviceProvider.GetRequiredService<PosDisplayState>(),
            _serviceProvider.GetRequiredService<BackupOperationService>(),
            _serviceProvider.GetRequiredService<AuthenticationService>(),
            _serviceProvider.GetRequiredService<WanxiangPOS.Application.Goods.GoodsManagementService>(),
            _serviceProvider.GetRequiredService<WanxiangPOS.Application.Inventory.InventoryManagementService>(),
            _serviceProvider.GetRequiredService<MemberManagementService>(),
            _serviceProvider.GetRequiredService<WanxiangPOS.Application.Pos.PosCashierService>(),
            _serviceProvider.GetRequiredService<SuspendedCartStore>(),
            _serviceProvider.GetRequiredService<WanxiangPOS.Application.Pos.OrderQueryService>(),
            _serviceProvider.GetRequiredService<WanxiangPOS.Application.Pos.OrderRefundService>(),
            _serviceProvider.GetRequiredService<ReceiptPrintCoordinator>(),
            _serviceProvider.GetRequiredService<UserManagementService>(),
            _serviceProvider.GetRequiredService<RoleManagementService>(),
            _serviceProvider.GetRequiredService<StoreConfigService>(),
            _serviceProvider.GetRequiredService<CustomerDisplayConfigService>(),
            _serviceProvider.GetRequiredService<CurrentUserSession>(),
            RefreshCustomerDisplayWindow,
            ToggleCustomerDisplayPreview,
            ShowLoginWindow);
    }

    private void ShowLoginWindow()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        var previousMainWindow = _mainWindow;

        _loginWindow = new LoginWindow(
            _serviceProvider.GetRequiredService<AuthenticationService>(),
            _serviceProvider.GetRequiredService<CurrentUserSession>(),
            ShowMainWindow);
        MainWindow = _loginWindow;
        _loginWindow.Show();

        previousMainWindow?.Close();
        if (ReferenceEquals(_mainWindow, previousMainWindow))
        {
            _mainWindow = null;
        }
    }

    private void ShowMainWindow()
    {
        var previousLoginWindow = _loginWindow;

        _mainWindow = BuildMainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();
        RefreshCustomerDisplayWindow();

        previousLoginWindow?.Close();
        if (ReferenceEquals(_loginWindow, previousLoginWindow))
        {
            _loginWindow = null;
        }
    }

    private void ShowFatalErrorAndExit(string title, string message, string? smokeReportPath, int exitCode)
    {
        try
        {
            _serviceProvider?.GetService<ILogger<App>>()?.LogCritical("{Title}: {Message}", title, message);
        }
        catch
        {
            // ignore logging failures during fatal abort
        }

        if (!string.IsNullOrWhiteSpace(smokeReportPath))
        {
            WriteSmokeReport(smokeReportPath, new
            {
                FatalError = true,
                Title = title,
                Message = message,
                Timestamp = DateTimeOffset.Now.ToString("O")
            });
        }
        else
        {
            System.Windows.MessageBox.Show(
                $"{title}\n\n{message}\n\n系统已安全中止启动，请检查日志或备份恢复。",
                "万象收银系统",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        Shutdown(exitCode);
    }

    private static void WriteSmokeReport(string reportPath, object payload)
    {
        var fullPath = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, JsonSerializer.Serialize(payload, JsonOptions));
    }
}
