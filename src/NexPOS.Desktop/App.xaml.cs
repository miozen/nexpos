using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Desktop.Pos;
using NexPOS.Desktop.Scheduling;
using NexPOS.Desktop.Shell;

namespace NexPOS.Desktop;

public partial class App : System.Windows.Application
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private SingleInstanceGuard? _singleInstanceGuard;
    private ServiceProvider? _serviceProvider;
    private DesktopLaunchOptions? _launchOptions;
    private BackgroundSchedulerService? _scheduler;
    private MainWindow? _mainWindow;
    private PosCheckoutWindow? _posWindow;
    private AdminWorkbenchWindow? _adminWindow;
    private Dispatcher? _adminDispatcher;
    private Thread? _adminThread;
    private int _isLaunchingAdmin;
    private LoginWindow? _loginWindow;
    private CustomerDisplayWindow? _customerWindow;
    private int _globalHandlersRegistered;

    internal static T? TryGetService<T>() where T : class
        => (Current as App)?._serviceProvider?.GetService<T>();

    private static void FreezeResources(ResourceDictionary? dict)
    {
        if (dict is null) return;
        foreach (var key in dict.Keys)
        {
            var val = dict[key];
            if (val is Freezable f && f.CanFreeze && !f.IsFrozen)
            {
                f.Freeze();
            }
            else if (val is Style style && !style.IsSealed)
            {
                style.Seal();
            }
            else if (val is FrameworkTemplate template && !template.IsSealed)
            {
                template.Seal();
            }
        }

        foreach (var merged in dict.MergedDictionaries)
        {
            FreezeResources(merged);
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        if (Interlocked.Exchange(ref _globalHandlersRegistered, 1) != 0)
        {
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            LogUnhandledException("MainUI.DispatcherUnhandledException", args.Exception);
            args.Handled = true;
            try
            {
                System.Windows.MessageBox.Show(
                    $"操作发生未预期异常，系统已自动拦截并记录日志：\n{args.Exception.Message}",
                    "NexPOS 异常拦截",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogUnhandledException($"AppDomain.UnhandledException(Terminating={args.IsTerminating})", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogUnhandledException("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private void LogUnhandledException(string source, Exception ex)
    {
        try
        {
            _serviceProvider?.GetService<ILogger<App>>()?.LogCritical(ex, "全局异常拦截 [{Source}]", source);
        }
        catch { }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var startupWatch = Stopwatch.StartNew();
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();
        FreezeResources(Resources);

        DesktopLaunchOptions launchOptions;
        try
        {
            launchOptions = DesktopCompositionRoot.BuildLaunchOptions(e.Args);
            _launchOptions = launchOptions;
        }
        catch (Exception ex)
        {
            ShowFatalErrorAndExit("配置初始化失败", ex.Message, smokeReportPath: null, exitCode: 1);
            return;
        }

        try
        {
            _singleInstanceGuard = SingleInstanceGuard.TryAcquire(launchOptions.MutexName);
        }
        catch (Exception ex)
        {
            ShowFatalErrorAndExit("单实例锁初始化失败", ex.Message, launchOptions.SmokeReportPath, exitCode: 1);
            return;
        }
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
                "NexPOS 已在运行中，请勿重复启动。",
                "NexPOS",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown(2);
            return;
        }

        try
        {
            _serviceProvider = DesktopCompositionRoot.BuildServiceProvider(launchOptions);
            var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
            logger.LogInformation("NexPOS 启动中。Env={Env}, DataDir={DataDir}",
                launchOptions.Storage.EnvironmentName,
                launchOptions.Storage.DataDirectory);

            var startupService = _serviceProvider.GetRequiredService<StartupRuntimeService>();
            var summary = await startupService.InitializeRuntimeAsync();

            if (launchOptions.SeedUatDemoData && !string.IsNullOrWhiteSpace(launchOptions.ExplicitDataDirectory))
            {
                await UatDemoDataSeeder.SeedAsync(_serviceProvider, logger);
            }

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
            var captureMode = !string.IsNullOrWhiteSpace(launchOptions.CaptureR30Directory);
            if (captureMode)
            {
                await RunR30CaptureAndPerfAsync(launchOptions.CaptureR30Directory!, startupWatch);
                Shutdown(0);
                return;
            }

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

            CloseAdminWindowSafely();

            if (_customerWindow is not null && _customerWindow.IsLoaded)
            {
                _customerWindow.Close();
            }

            var sp = _serviceProvider;
            _serviceProvider = null;
            SqliteConnection.ClearAllPools();
            sp?.Dispose();
        }
        catch (Exception ex)
        {
            LogUnhandledException("App.OnExit", ex);
        }
        finally
        {
            _singleInstanceGuard?.Dispose();
        }

        base.OnExit(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                RefreshCustomerDisplayWindow();
            }
            catch (Exception ex)
            {
                LogUnhandledException("App.OnDisplaySettingsChanged", ex);
            }
        });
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
        // STAB-23: 若当前为单屏手动预览窗口，接入副屏时先关闭再创建正式副屏窗口，防止拔掉副屏后滞留无边框置顶窗
        if (_customerWindow is not null && _customerWindow.IsManualPreview)
        {
            _customerWindow.Close();
            _customerWindow = null;
        }

        if (_customerWindow is null)
        {
            var configService = _serviceProvider?.GetService<NexPOS.Application.System.CustomerDisplayConfigService>();
            _customerWindow = new CustomerDisplayWindow(displayState, isManualPreview: false, configService);
            _customerWindow.Closed += (_, _) =>
            {
                _customerWindow = null;
                displayState.IsManualPreviewOpen = false;
            };
        }

        _customerWindow.ShowInTaskbar = false;
        _customerWindow.WindowState = WindowState.Normal;
        _customerWindow.WindowStyle = WindowStyle.None;
        _customerWindow.ResizeMode = ResizeMode.NoResize;
        _customerWindow.Topmost = true;

        if (!_customerWindow.IsVisible)
        {
            // 先显示以获取真实 PresentationSource，再按物理像素->DIP 两次校准，解决主副屏混合 DPI 偏移屏外问题
            _customerWindow.Left = 0;
            _customerWindow.Top = 0;
            _customerWindow.Show();
        }

        ApplyMonitorBoundsInDips(_customerWindow, target);
        // 若移动至不同 DPI 屏幕，重新读取目标屏 TransformFromDevice 做二次校准
        ApplyMonitorBoundsInDips(_customerWindow, target);
        displayState.IsManualPreviewOpen = true;
    }

    private static void ApplyMonitorBoundsInDips(Window window, MonitorBounds target)
    {
        var source = PresentationSource.FromVisual(window);
        var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = transform.Transform(new Point(target.LeftPx, target.TopPx));
        var bottomRight = transform.Transform(new Point(target.LeftPx + target.WidthPx, target.TopPx + target.HeightPx));

        window.Left = topLeft.X;
        window.Top = topLeft.Y;
        window.Width = Math.Max(320, bottomRight.X - topLeft.X);
        window.Height = Math.Max(240, bottomRight.Y - topLeft.Y);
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
            _serviceProvider.GetRequiredService<NexPOS.Application.Goods.GoodsManagementService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Inventory.InventoryManagementService>(),
            _serviceProvider.GetRequiredService<MemberManagementService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.PosCashierService>(),
            _serviceProvider.GetRequiredService<SuspendedCartStore>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderQueryService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderRefundService>(),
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
        var previousPosWindow = _posWindow;

        _serviceProvider.GetRequiredService<AuthenticationService>().Logout();

        _loginWindow = new LoginWindow(
            _serviceProvider.GetRequiredService<AuthenticationService>(),
            _serviceProvider.GetRequiredService<CurrentUserSession>(),
            ShowPosCheckoutWindow,
            _launchOptions?.Storage.DataDirectory);
        MainWindow = _loginWindow;
        _loginWindow.Show();

        CloseAdminWindowSafely();
        previousPosWindow?.Close();
        previousMainWindow?.Close();
        if (ReferenceEquals(_posWindow, previousPosWindow)) _posWindow = null;
        if (ReferenceEquals(_mainWindow, previousMainWindow)) _mainWindow = null;
    }

    /// <summary>UI-002：登录成功后直接进入收银台主窗口。</summary>
    private void ShowPosCheckoutWindow()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        var previousLoginWindow = _loginWindow;

        _posWindow = new PosCheckoutWindow(
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.PosCashierService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Goods.GoodsManagementService>(),
            _serviceProvider.GetRequiredService<MemberManagementService>(),
            _serviceProvider.GetRequiredService<PosDisplayState>(),
            _serviceProvider.GetRequiredService<SuspendedCartStore>(),
            _serviceProvider.GetRequiredService<ReceiptPrintCoordinator>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderQueryService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderRefundService>(),
            _serviceProvider.GetRequiredService<CurrentUserSession>(),
            onOpenAdminWorkbench: OpenAdminWorkbenchWithAuth,
            onSwitchCashier: ShowLoginWindow,
            inventoryService: _serviceProvider.GetRequiredService<NexPOS.Application.Inventory.InventoryManagementService>(),
            assetService: _serviceProvider.GetRequiredService<MemberAssetBenefitService>(),
            marketingService: _serviceProvider.GetRequiredService<NexPOS.Application.Marketing.MarketingCouponService>(),
            financeService: _serviceProvider.GetRequiredService<NexPOS.Application.Finance.FinanceAnalyticsService>(),
            dictService: _serviceProvider.GetRequiredService<SystemDictService>());

        MainWindow = _posWindow;
        _posWindow.Show();
        RefreshCustomerDisplayWindow();

        previousLoginWindow?.Close();
        if (ReferenceEquals(_loginWindow, previousLoginWindow))
        {
            _loginWindow = null;
        }
    }

    /// <summary>UI-003 / UI-014：从收银台进入后台必须进行独立管理员二次认证；后台运行在独立 STA UI 线程，前后台弹窗互不阻塞。</summary>
    private void OpenAdminWorkbenchWithAuth()
    {
        if (_serviceProvider is null || _posWindow is null)
        {
            return;
        }

        var existingAdmin = _adminWindow;
        var existingDispatcher = _adminDispatcher;
        if (existingAdmin is not null && existingDispatcher is not null && !existingDispatcher.HasShutdownStarted)
        {
            existingDispatcher.BeginInvoke(() =>
            {
                if (existingAdmin.WindowState == WindowState.Minimized)
                {
                    existingAdmin.WindowState = WindowState.Normal;
                }

                existingAdmin.Activate();
            });
            return;
        }

        var authService = _serviceProvider.GetRequiredService<AuthenticationService>();
        var session = _serviceProvider.GetRequiredService<CurrentUserSession>();
        var storage = _serviceProvider.GetRequiredService<NexPosStorageOptions>();

        var authDialog = new AdminAuthDialog(authService, session, storage.DataDirectory)
        {
            Owner = _posWindow
        };
        if (authDialog.ShowDialog() != true)
        {
            _ = _posWindow.OnReturnedFromAdminAsync();
            return;
        }

        var sp = _serviceProvider;
        var mainDispatcher = Dispatcher;

        if (Interlocked.CompareExchange(ref _isLaunchingAdmin, 1, 0) != 0)
        {
            return;
        }

        var adminThread = new Thread(() =>
        {
            var adminDispatcher = Dispatcher.CurrentDispatcher;
            adminDispatcher.UnhandledException += (_, args) =>
            {
                LogUnhandledException("AdminUI.DispatcherUnhandledException", args.Exception);
                args.Handled = true;
                try
                {
                    System.Windows.MessageBox.Show(
                        $"后台操作发生未预期异常，系统已自动拦截并记录日志：\n{args.Exception.Message}",
                        "NexPOS 后台异常拦截",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                catch { }
            };

            try
            {
                _adminDispatcher = adminDispatcher;

                var win = new AdminWorkbenchWindow(
                    authService,
                    session,
                    sp.GetRequiredService<MemberManagementService>(),
                    sp.GetRequiredService<NexPOS.Application.Goods.GoodsManagementService>(),
                    sp.GetRequiredService<NexPOS.Application.Inventory.InventoryManagementService>(),
                    sp.GetRequiredService<NexPOS.Application.Pos.OrderQueryService>(),
                    sp.GetRequiredService<NexPOS.Application.Pos.OrderRefundService>(),
                    sp.GetRequiredService<ReceiptPrintCoordinator>(),
                    sp.GetRequiredService<UserManagementService>(),
                    sp.GetRequiredService<RoleManagementService>(),
                    sp.GetRequiredService<StoreConfigService>(),
                    sp.GetRequiredService<CustomerDisplayConfigService>(),
                    sp.GetRequiredService<BackupOperationService>(),
                    onExited: () =>
                    {
                        _adminWindow = null;
                        _adminDispatcher = null;
                        _adminThread = null;
                        mainDispatcher.BeginInvoke(() =>
                        {
                            if (_posWindow is not null && _posWindow.IsLoaded)
                            {
                                _ = _posWindow.OnReturnedFromAdminAsync();
                            }
                        });
                    },
                    assetService: sp.GetRequiredService<MemberAssetBenefitService>(),
                    marketingService: sp.GetRequiredService<NexPOS.Application.Marketing.MarketingCouponService>(),
                    financeService: sp.GetRequiredService<NexPOS.Application.Finance.FinanceAnalyticsService>(),
                    dictService: sp.GetRequiredService<SystemDictService>(),
                    permissionService: sp.GetRequiredService<SystemPermissionService>(),
                    displayState: sp.GetRequiredService<PosDisplayState>(),
                    cashierService: sp.GetRequiredService<NexPOS.Application.Pos.PosCashierService>(),
                    cloudSyncService: sp.GetRequiredService<NexPOS.Application.CloudSync.MemberCloudSyncService>(),
                    operatingLedgerService: sp.GetRequiredService<NexPOS.Application.Finance.OperatingLedgerService>(),
                    cloudBackupService: sp.GetRequiredService<CloudBackupService>());

                win.Closed += (_, _) => adminDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                _adminWindow = win;
                win.Show();
                Interlocked.Exchange(ref _isLaunchingAdmin, 0);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _isLaunchingAdmin, 0);
                _adminWindow = null;
                _adminDispatcher = null;
                _adminThread = null;
                LogUnhandledException("AdminUI.ThreadStartup", ex);
            }
        })
        {
            Name = "NexPOS.AdminUI",
            IsBackground = true
        };
        adminThread.SetApartmentState(ApartmentState.STA);
        _adminThread = adminThread;
        adminThread.Start();
    }

    private void CloseAdminWindowSafely()
    {
        var win = _adminWindow;
        var dispatcher = _adminDispatcher;
        var thread = _adminThread;
        _adminWindow = null;
        _adminDispatcher = null;
        _adminThread = null;
        Interlocked.Exchange(ref _isLaunchingAdmin, 0);
        if (win is null) return;

        try
        {
            if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            {
                var op = dispatcher.BeginInvoke(() =>
                {
                    if (win.IsLoaded) win.Close();
                });
                op.Wait(TimeSpan.FromSeconds(3));
            }
            else if (win.Dispatcher.CheckAccess() && win.IsLoaded)
            {
                win.Close();
            }

            if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                thread.Join(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex)
        {
            LogUnhandledException("App.CloseAdminWindowSafely", ex);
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
                "NexPOS",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        Shutdown(exitCode);
    }

    private async Task RunR30CaptureAndPerfAsync(string outputDir, Stopwatch startupWatch)
    {
        if (_serviceProvider is null)
        {
            return;
        }

        Directory.CreateDirectory(outputDir);
        var authService = _serviceProvider.GetRequiredService<AuthenticationService>();
        var session = _serviceProvider.GetRequiredService<CurrentUserSession>();
        var memberService = _serviceProvider.GetRequiredService<MemberManagementService>();

        // 1. Login window cold start & capture
        ShowLoginWindow();
        await WaitForUiIdleAsync();
        var coldStartToLoginMs = startupWatch.ElapsedMilliseconds;
        CaptureWindowPng(_loginWindow!, Path.Combine(outputDir, "01-login.png"));

        // 2. Login -> POS Checkout window
        var loginWatch = Stopwatch.StartNew();
        await authService.LoginAsync("admin", "Admin@12345");
        ShowPosCheckoutWindow();
        await WaitForUiIdleAsync();
        var loginToPosMs = loginWatch.ElapsedMilliseconds;
        CaptureWindowPng(_posWindow!, Path.Combine(outputDir, "02-pos-checkout.png"));

        // 3. Independent Admin Auth -> Seed sample members -> Admin Workbench capture
        await authService.AuthenticateAdminAsync("admin", "Admin@12345");
        using (session.BeginAdminScope())
        {
            var existing = await memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 5));
            if (existing.Total == 0)
            {
                await memberService.UpsertAsync(new MemberUpsertRequest(null, "林清韵", "MEMBER", "13800138001", "", "", "", "", 0m, "常客 · 偏好护肤品类", new Dictionary<string, string>()));
                await memberService.UpsertAsync(new MemberUpsertRequest(null, "周明轩", "MEMBER", "13900139002", "", "", "", "", 0m, "绿叶会员", new Dictionary<string, string>()));
                await memberService.UpsertAsync(new MemberUpsertRequest(null, "陈思瑶", "MEMBER", "13700137003", "", "", "", "", 0m, "周末消费活跃", new Dictionary<string, string>()));
            }
        }

        _adminWindow = new AdminWorkbenchWindow(
            authService,
            session,
            memberService,
            _serviceProvider.GetRequiredService<NexPOS.Application.Goods.GoodsManagementService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Inventory.InventoryManagementService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderQueryService>(),
            _serviceProvider.GetRequiredService<NexPOS.Application.Pos.OrderRefundService>(),
            _serviceProvider.GetRequiredService<ReceiptPrintCoordinator>(),
            _serviceProvider.GetRequiredService<UserManagementService>(),
            _serviceProvider.GetRequiredService<RoleManagementService>(),
            _serviceProvider.GetRequiredService<StoreConfigService>(),
            _serviceProvider.GetRequiredService<CustomerDisplayConfigService>(),
            _serviceProvider.GetRequiredService<BackupOperationService>(),
            onExited: () => { _adminWindow = null; },
            assetService: _serviceProvider.GetRequiredService<MemberAssetBenefitService>(),
            marketingService: _serviceProvider.GetRequiredService<NexPOS.Application.Marketing.MarketingCouponService>(),
            financeService: _serviceProvider.GetRequiredService<NexPOS.Application.Finance.FinanceAnalyticsService>(),
            dictService: _serviceProvider.GetRequiredService<SystemDictService>(),
            permissionService: _serviceProvider.GetRequiredService<SystemPermissionService>(),
            displayState: _serviceProvider.GetRequiredService<PosDisplayState>(),
            cashierService: _serviceProvider.GetRequiredService<NexPOS.Application.Pos.PosCashierService>(),
            cloudSyncService: _serviceProvider.GetRequiredService<NexPOS.Application.CloudSync.MemberCloudSyncService>(),
            cloudBackupService: _serviceProvider.GetRequiredService<CloudBackupService>());
        _adminWindow.Show();
        await WaitForUiIdleAsync(450);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "03-admin-member-profile.png"));

        // 4. Capture R3.1 User & Role + R3.2 Goods/Brand/Combo pages + measure page switch time
        var switchWatch = Stopwatch.StartNew();
        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysUsers);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "04-admin-users.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysRoles);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "05-admin-roles.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyGoodsList);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "06-admin-goods.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyGoodsBrand);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "07-admin-brands.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyGoodsCombo);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "08-admin-combos.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMemberRank);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "09-admin-member-rank.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMemberLog);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "10-admin-member-log.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMemberStatus);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "11-admin-member-status.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyStockInbound);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "12-admin-stock-inbound.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyStockLog);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "13-admin-stock-log.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyStockAnalysis);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "14-admin-stock-analysis.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyTurnoverWarning);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "15-admin-turnover-warning.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySalesOrders);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "16-admin-sales-orders.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMemberBenefits);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "17-admin-member-benefits.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyBenefitTiers);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "18-admin-benefit-tiers.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyAmountPackages);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "19-admin-amount-packages.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyCouponRules);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "20-admin-coupon-rules.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMarketingBoard);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "21-admin-marketing-board.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyFinanceToday);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "22-admin-finance-today.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyShiftHandover);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "23-admin-shift-handover.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyDashboard);
        await WaitForUiIdleAsync(250);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "24-admin-dashboard.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysDict);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "25-admin-dict.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysPrintConfig);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "26-admin-print.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysStrategy);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "27-admin-strategy.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysBackup);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "28-admin-backup.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysPermissions);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "29-admin-permissions.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeySysCustomerDisplay);
        await WaitForUiIdleAsync(200);
        CaptureWindowPng(_adminWindow, Path.Combine(outputDir, "30-admin-customer-display.png"));

        _adminWindow.NavigateToKey(AdminMenuTreeBuilder.KeyMemberProfile);
        await WaitForUiIdleAsync(150);
        var pageSwitchMs = switchWatch.ElapsedMilliseconds / 22;

        // 5. Verify admin logout releases admin session while cashier remains intact
        _adminWindow.Close();
        await WaitForUiIdleAsync(150);
        var adminClearedAfterExit = !session.IsAdminSessionActive;
        var cashierStillIntact = session.CashierUser is not null && session.CashierUser.Username == "admin";

        var workingSetMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 1);
        var dpi = VisualTreeHelper.GetDpi(_posWindow!);
        WriteSmokeReport(Path.Combine(outputDir, "r30-perf-report.json"), new
        {
            CapturedAt = DateTimeOffset.Now.ToString("O"),
            ColdStartToLoginMs = coldStartToLoginMs,
            LoginToPosMs = loginToPosMs,
            AdminPageSwitchMs = pageSwitchMs,
            WorkingSetMb = workingSetMb,
            DpiScaleX = dpi.DpiScaleX,
            DpiScaleY = dpi.DpiScaleY,
            AdminClearedAfterExit = adminClearedAfterExit,
            CashierStillIntact = cashierStillIntact
        });
    }

    private static async Task WaitForUiIdleAsync(int delayMs = 250)
    {
        await Task.Delay(delayMs);
        await Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void CaptureWindowPng(Window window, string filePath)
    {
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
        var rtb = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static void WriteSmokeReport(string reportPath, object payload)
    {
        try
        {
            var fullPath = Path.GetFullPath(reportPath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(fullPath, JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch { }
    }
}
