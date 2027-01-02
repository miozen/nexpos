using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.CloudSync;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin.Pages;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin;

/// <summary>
/// 独立后台管理工作台（UI-001 / UI-006 / UI-008 / UI-009 / UI-014 / UI-015）：
/// 左侧多级树形导航 + 顶部路径与管理员信息 + 中央按需加载单一工作区；
/// 退出时立即释放独立管理员会话并清空后台状态存储。
/// </summary>
public partial class AdminWorkbenchWindow : Window
{
    private readonly AuthenticationService _authService;
    private readonly CurrentUserSession _session;
    private readonly MemberManagementService _memberService;
    private readonly MemberAssetBenefitService? _assetService;
    private readonly MarketingCouponService? _marketingService;
    private readonly FinanceAnalyticsService? _financeService;
    private readonly OperatingLedgerService? _operatingLedgerService;
    private readonly SystemDictService? _dictService;
    private readonly SystemPermissionService? _permissionService;
    private readonly PosDisplayState? _displayState;
    private readonly PosCashierService? _cashierService;
    private readonly MemberCloudSyncService? _cloudSyncService;
    private readonly GoodsManagementService _goodsService;
    private readonly InventoryManagementService _inventoryService;
    private readonly OrderQueryService _orderQueryService;
    private readonly OrderRefundService _orderRefundService;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly UserManagementService _userService;
    private readonly RoleManagementService _roleService;
    private readonly StoreConfigService _storeConfigService;
    private readonly CustomerDisplayConfigService _displayConfigService;
    private readonly BackupOperationService _backupService;
    private readonly CloudBackupService? _cloudBackupService;
    private readonly Action _onExited;
    private readonly AdminWorkspaceStateStore _stateStore = new();
    private ObservableCollection<AdminMenuNode> _menuTree;

    private IAdminPage? _currentPage;
    private AdminMenuNode? _currentNode;
    private bool _isSidebarCollapsed;
    private bool _suppressNavChange;
    private bool _isConfirmingNav;

    public AdminWorkbenchWindow(
        AuthenticationService authService,
        CurrentUserSession session,
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        InventoryManagementService inventoryService,
        OrderQueryService orderQueryService,
        OrderRefundService orderRefundService,
        ReceiptPrintCoordinator receiptPrint,
        UserManagementService userService,
        RoleManagementService roleService,
        StoreConfigService storeConfigService,
        CustomerDisplayConfigService displayConfigService,
        BackupOperationService backupService,
        Action onExited,
        MemberAssetBenefitService? assetService = null,
        MarketingCouponService? marketingService = null,
        FinanceAnalyticsService? financeService = null,
        SystemDictService? dictService = null,
        SystemPermissionService? permissionService = null,
        PosDisplayState? displayState = null,
        PosCashierService? cashierService = null,
        MemberCloudSyncService? cloudSyncService = null,
        OperatingLedgerService? operatingLedgerService = null,
        CloudBackupService? cloudBackupService = null)
    {
        InitializeComponent();
        AdminVersionText.Text = Shell.AppVersionInfo.DisplayBadge;
        AdminVersionBadge.ToolTip = Shell.AppVersionInfo.FullDisplayText;
        BrandCollapsedPanel.ToolTip = Shell.AppVersionInfo.FullDisplayText;
        _authService = authService;
        _session = session;
        _memberService = memberService;
        _assetService = assetService;
        _marketingService = marketingService;
        _financeService = financeService;
        _operatingLedgerService = operatingLedgerService;
        _dictService = dictService;
        _permissionService = permissionService;
        _displayState = displayState;
        _cashierService = cashierService;
        _cloudSyncService = cloudSyncService;
        _cloudBackupService = cloudBackupService;
        _goodsService = goodsService;
        _inventoryService = inventoryService;
        _orderQueryService = orderQueryService;
        _orderRefundService = orderRefundService;
        _receiptPrint = receiptPrint;
        _userService = userService;
        _roleService = roleService;
        _storeConfigService = storeConfigService;
        _displayConfigService = displayConfigService;
        _backupService = backupService;
        _onExited = onExited;

        var admin = _session.AdminUser;
        AdminUserBadgeText.Text = admin is null
            ? "未认证"
            : $"{admin.DisplayName}（{admin.Username}）";

        _menuTree = AdminMenuTreeBuilder.Build(_session);
        NavTree.ItemsSource = _menuTree;
        CollapsedNavItems.ItemsSource = _menuTree;

        Closing += OnWorkbenchClosing;
        Closed += OnWorkbenchClosed;
        Loaded += OnWorkbenchLoaded;
    }

    public string? CurrentPageKey => _currentPage?.PageKey;

    private async void OnWorkbenchLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ReloadMenuTreeAsync(preserveSelection: false);
            var defaultNode = AdminMenuTreeBuilder.FindByKey(_menuTree, AdminMenuTreeBuilder.KeyDashboard)
                              ?? FindFirstLeaf(_menuTree);
            if (defaultNode is not null)
            {
                NavigateToNode(defaultNode);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"后台工作台初始化失败：{ex.Message}", "后台管理", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public async Task ReloadMenuTreeAsync(bool preserveSelection = true)
    {
        if (_permissionService is null) return;
        try
        {
            var currentKey = _currentNode?.Key;
            var overrides = await _permissionService.ListForNavigationAsync();
            var expandedKeys = _menuTree.Where(x => x.IsExpanded).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            var rebuilt = AdminMenuTreeBuilder.Build(_session, overrides);
            foreach (var g in rebuilt)
            {
                if (expandedKeys.Contains(g.Key)) g.IsExpanded = true;
            }

            _suppressNavChange = true;
            _menuTree = rebuilt;
            NavTree.ItemsSource = _menuTree;
            CollapsedNavItems.ItemsSource = _menuTree;
            if (preserveSelection && !string.IsNullOrEmpty(currentKey))
            {
                var found = AdminMenuTreeBuilder.FindByKey(_menuTree, currentKey);
                if (found is not null)
                {
                    found.IsSelected = true;
                    AdminMenuTreeBuilder.MarkActiveRail(_menuTree, found);
                    _currentNode = found;
                }
            }
            _suppressNavChange = false;
        }
        catch
        {
            // 保底保留默认菜单树
        }
    }

    public bool NavigateToKey(string key)
    {
        var node = AdminMenuTreeBuilder.FindByKey(_menuTree, key);
        if (node is null)
        {
            return false;
        }

        return NavigateToNode(node);
    }

    private void OnNavTreeItemPreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is TreeViewItem item && item.DataContext is AdminMenuNode node && node.IsGroup)
        {
            // 仅拦截点击在当前分组行本身（而非点击子 TreeViewItem 冒泡上来的事件）
            if (ReferenceEquals(FindVisualParentTreeViewItem(e.OriginalSource as DependencyObject), item))
            {
                node.IsExpanded = !node.IsExpanded;
                e.Handled = true;
            }
        }
    }

    private static TreeViewItem? FindVisualParentTreeViewItem(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is TreeViewItem tvi) return tvi;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void OnNavSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_suppressNavChange || _isConfirmingNav || e.NewValue is not AdminMenuNode node)
        {
            return;
        }

        if (node.IsGroup)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }

        ActivateLeafNode(node);
    }

    private void ActivateLeafNode(AdminMenuNode node)
    {
        if (string.Equals(node.Key, AdminMenuTreeBuilder.KeyPosReturn, StringComparison.Ordinal))
        {
            Close();
            return;
        }

        if (_currentNode is not null && string.Equals(_currentNode.Key, node.Key, StringComparison.Ordinal))
        {
            return;
        }

        if (!NavigateToNode(node))
        {
            RestorePreviousNavSelection();
        }
    }

    private bool NavigateToNode(AdminMenuNode target)
    {
        if (_currentPage is not null)
        {
            if (_currentPage.HasUnsavedChanges)
            {
                _isConfirmingNav = true;
                bool confirmed;
                try
                {
                    confirmed = NebulaConfirmDialog.Confirm(
                        this,
                        "离开页面确认",
                        _currentPage.UnsavedChangesMessage,
                        confirmText: "确认离开",
                        isDanger: true);
                }
                finally
                {
                    _isConfirmingNav = false;
                }

                if (!confirmed)
                {
                    return false;
                }
            }

            _currentPage.SaveState(_stateStore);
            _currentPage.DisposePage();
        }

        var nextPage = CreatePage(target);
        _currentPage = nextPage;
        _currentNode = target;
        PageHost.Content = nextPage;
        BreadcrumbText.Text = string.IsNullOrWhiteSpace(target.BreadcrumbPath) ? target.Title : target.BreadcrumbPath;

        _suppressNavChange = true;
        AdminMenuTreeBuilder.ClearSelection(_menuTree);
        target.IsSelected = true;
        AdminMenuTreeBuilder.MarkActiveRail(_menuTree, target);
        _suppressNavChange = false;
        return true;
    }

    private void RestorePreviousNavSelection()
    {
        if (_currentNode is null)
        {
            return;
        }

        // 模态确认弹窗关闭后 WPF 会将键盘焦点回弹至刚点击的新 TreeViewItem，
        // 触发其自动 IsSelected=true 并再次引发 SelectedItemChanged 形成死循环。
        // 保持 _suppressNavChange 直到 Input 队列中焦点回弹完成后再恢复，并将焦点移回当前内容区。
        _suppressNavChange = true;
        AdminMenuTreeBuilder.ClearSelection(_menuTree);
        _currentNode.IsSelected = true;
        AdminMenuTreeBuilder.MarkActiveRail(_menuTree, _currentNode);

        if (PageHost.Content is UIElement contentElement)
        {
            contentElement.Focusable = true;
            System.Windows.Input.Keyboard.Focus(contentElement);
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_currentNode is not null)
            {
                AdminMenuTreeBuilder.ClearSelection(_menuTree);
                _currentNode.IsSelected = true;
                AdminMenuTreeBuilder.MarkActiveRail(_menuTree, _currentNode);
            }
            _suppressNavChange = false;
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private IAdminPage CreatePage(AdminMenuNode node)
    {
        if (string.Equals(node.Key, AdminMenuTreeBuilder.KeyMemberProfile, StringComparison.Ordinal))
        {
            return new MemberProfileSamplePage(_memberService, _session, _stateStore, _assetService);
        }

        return node.Key switch
        {
            AdminMenuTreeBuilder.KeyMemberRank =>
                new MemberRankPage(_memberService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyMemberLog =>
                new MemberLogPage(_memberService, _session, _stateStore, _assetService),

            AdminMenuTreeBuilder.KeyMemberStatus =>
                new MemberStatusPage(_memberService, _session, _stateStore, _marketingService),

            AdminMenuTreeBuilder.KeyMemberBenefits when _assetService is not null =>
                new MemberBenefitPage(_assetService, _memberService, _goodsService, _session, _stateStore, _orderQueryService, useCashierSession: false, cashierService: _cashierService, dictService: _dictService),

            AdminMenuTreeBuilder.KeyBenefitTiers when _assetService is not null =>
                new BenefitTierPage(_assetService, _goodsService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyAmountPackages when _assetService is not null =>
                new AmountPackagePage(_assetService, _goodsService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyDashboard when _financeService is not null =>
                new DashboardPage(_financeService, _session),

            AdminMenuTreeBuilder.KeyFinanceToday when _financeService is not null =>
                new FinanceTodayPage(_financeService, _session, key => NavigateToKey(key)),

            AdminMenuTreeBuilder.KeyShiftHandover when _financeService is not null =>
                new ShiftHandoverPage(_financeService, _session, _receiptPrint),

            AdminMenuTreeBuilder.KeyProfitBoard when _financeService is not null =>
                new ProfitBoardPage(_financeService, _session, _goodsService),

            AdminMenuTreeBuilder.KeyGrossMarginAudit when _financeService is not null =>
                new GrossMarginAuditPage(_financeService, _orderQueryService, _orderRefundService, _receiptPrint, _session),

            AdminMenuTreeBuilder.KeyPayChannelAnalysis when _financeService is not null =>
                new PayChannelAnalysisPage(_financeService, _session),

            AdminMenuTreeBuilder.KeyRiskRadar when _financeService is not null =>
                new RiskRadarPage(_financeService, _orderQueryService, _orderRefundService, _receiptPrint, _session),

            AdminMenuTreeBuilder.KeyOperatingLedger when _operatingLedgerService is not null =>
                new OperatingLedgerPage(_operatingLedgerService, _session),

            AdminMenuTreeBuilder.KeyOperatingProfit when _financeService is not null =>
                new OperatingProfitPage(_financeService, _session, key => NavigateToKey(key)),

            AdminMenuTreeBuilder.KeyFinanceAudit when _financeService is not null =>
                new FinanceAuditPage(_financeService, _orderQueryService, _orderRefundService, _receiptPrint, _session),

            AdminMenuTreeBuilder.KeySalesOverview when _financeService is not null =>
                new SalesOverviewPage(_financeService, _session),

            AdminMenuTreeBuilder.KeyPerformanceReport when _financeService is not null =>
                new PerformanceReportPage(_financeService, _session, _orderQueryService),

            AdminMenuTreeBuilder.KeyTrafficAnalysis when _financeService is not null =>
                new TrafficAnalysisPage(_financeService, _session),

            AdminMenuTreeBuilder.KeyTideAnalysis when _financeService is not null =>
                new TideAnalysisPage(_financeService, _session),

            AdminMenuTreeBuilder.KeyCouponRules when _marketingService is not null =>
                new CouponRulePage(_marketingService, _memberService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyMarketingBoard when _marketingService is not null =>
                new MarketingBoardPage(_marketingService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyGoodsList =>
                new GoodsManagementPage(_goodsService, _session, _stateStore, _inventoryService),

            AdminMenuTreeBuilder.KeyGoodsBrand =>
                new BrandManagementPage(_goodsService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyGoodsCombo =>
                new ComboManagementPage(_goodsService, _session, _stateStore),

            AdminMenuTreeBuilder.KeySalesOrders =>
                new SalesOrderPage(_orderQueryService, _orderRefundService, _receiptPrint, _session, _stateStore),

            AdminMenuTreeBuilder.KeyStockInbound =>
                new InventoryDocPage(InventoryDocMode.Inbound, _inventoryService, _session),

            AdminMenuTreeBuilder.KeyStockCheck =>
                new InventoryDocPage(InventoryDocMode.Check, _inventoryService, _session),

            AdminMenuTreeBuilder.KeyStockOutbound =>
                new InventoryDocPage(InventoryDocMode.Outbound, _inventoryService, _session),

            AdminMenuTreeBuilder.KeyStockLog =>
                new StockLogPage(_inventoryService, _session, _stateStore, _orderQueryService, _receiptPrint),

            AdminMenuTreeBuilder.KeyStockAnalysis =>
                new StockAnalysisPage(_inventoryService, _session, _stateStore),

            AdminMenuTreeBuilder.KeyTurnoverWarning =>
                new TurnoverWarningPage(_inventoryService, _session, _stateStore),

            AdminMenuTreeBuilder.KeySysUsers =>
                new UserManagementPage(_userService, _session, _stateStore),

            AdminMenuTreeBuilder.KeySysRoles =>
                new RoleManagementPage(_roleService, _session, _stateStore),

            AdminMenuTreeBuilder.KeySysPermissions when _permissionService is not null =>
                new PermissionCatalogPage(_permissionService, _session, () => _ = ReloadMenuTreeAsync()),

            AdminMenuTreeBuilder.KeySysDict when _dictService is not null =>
                new DictManagementPage(_dictService, _session),

            AdminMenuTreeBuilder.KeySysCustomerDisplay =>
                new CustomerDisplayConfigPage(_displayConfigService, _session, _displayState),

            AdminMenuTreeBuilder.KeySysPrintConfig =>
                new PrintConfigPage(_storeConfigService, _receiptPrint, _session),

            AdminMenuTreeBuilder.KeySysStrategy =>
                new StrategyAndStorePage(_storeConfigService, _session),

            AdminMenuTreeBuilder.KeySysBackup =>
                new BackupRestorePage(_backupService, _session, _cloudBackupService),

            AdminMenuTreeBuilder.KeySysCloudSync when _cloudSyncService is not null =>
                new CloudSyncPage(_cloudSyncService, _session),

            _ => new UnmigratedModulePage(
                node.Key,
                node.Title,
                node.PlannedStage,
                $"「{node.Title}」尚未进入迁移实施阶段（规划阶段：{node.PlannedStage}）。本页面仅展示规划状态，不会执行或伪造业务操作。")
        };
    }

    private void OpenScopedDialog(Func<Window> factory)
    {
        using (_session.BeginAdminScope())
        {
            var window = factory();
            window.Owner = this;
            window.ShowDialog();
        }
    }

    private async Task RunBackupAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var result = await _backupService.CreateManualBackupAsync();
                MessageBox.Show($"热备创建成功：\n{result.ArchivePath}", "一键备份", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"热备失败：{ex.Message}", "一键备份", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        _isSidebarCollapsed = !_isSidebarCollapsed;
        RailFlyoutPopup.IsOpen = false;
        SidebarColumn.Width = new GridLength(_isSidebarCollapsed ? 64 : 188);
        BrandExpandedPanel.Visibility = _isSidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        BrandCollapsedPanel.Visibility = _isSidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
        NavTree.Visibility = _isSidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapsedNavRail.Visibility = _isSidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarReturnText.Visibility = _isSidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarReturnPosButton.HorizontalAlignment = _isSidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        SidebarReturnPosButton.Width = _isSidebarCollapsed ? 42 : double.NaN;
        SidebarReturnPosButton.Padding = _isSidebarCollapsed ? new Thickness(0) : new Thickness(8, 0, 8, 0);
    }

    private void OnRailItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AdminMenuNode node } btn)
        {
            return;
        }

        if (!node.IsGroup)
        {
            RailFlyoutPopup.IsOpen = false;
            ActivateLeafNode(node);
            return;
        }

        if (RailFlyoutPopup.IsOpen && ReferenceEquals(RailFlyoutPopup.PlacementTarget, btn))
        {
            RailFlyoutPopup.IsOpen = false;
            return;
        }

        RailFlyoutTitle.Text = node.Title;
        RailFlyoutItems.ItemsSource = node.Children;
        RailFlyoutPopup.PlacementTarget = btn;
        RailFlyoutPopup.IsOpen = true;
    }

    private void OnRailFlyoutChildClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AdminMenuNode child })
        {
            return;
        }

        RailFlyoutPopup.IsOpen = false;
        if (child.IsGroup && child.Children.Count > 0)
        {
            ActivateLeafNode(child.Children[0]);
            return;
        }

        ActivateLeafNode(child);
    }

    private void OnAdminAccountButtonClick(object sender, RoutedEventArgs e)
    {
        if (AdminAccountButton.ContextMenu is not null)
        {
            AdminAccountButton.ContextMenu.PlacementTarget = AdminAccountButton;
            AdminAccountButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            AdminAccountButton.ContextMenu.IsOpen = true;
        }
    }

    private void OnChangeAdminPasswordClick(object sender, RoutedEventArgs e)
    {
        var admin = _session.AdminUser;
        if (admin is null)
        {
            return;
        }

        using (_session.BeginAdminScope())
        {
            var dialog = new ChangePasswordWindow(_authService, admin.Id, forced: false)
            {
                Owner = this
            };
            if (dialog.ShowDialog() == true)
            {
                MessageBox.Show("管理员密码已修改，下次登录请使用新密码。", "修改密码", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void OnExitAdminClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnWorkbenchClosing(object? sender, CancelEventArgs e)
    {
        if (_currentPage is not null && _currentPage.HasUnsavedChanges)
        {
            var confirmed = NebulaConfirmDialog.Confirm(
                this,
                "退出后台确认",
                $"{_currentPage.UnsavedChangesMessage}\n\n退出后台后将立即释放当前管理员会话。",
                confirmText: "确认退出",
                isDanger: true);
            if (!confirmed)
            {
                e.Cancel = true;
            }
        }
    }

    private void OnWorkbenchClosed(object? sender, EventArgs e)
    {
        _currentPage?.DisposePage();
        _currentPage = null;
        _stateStore.Clear();
        _authService.LogoutAdmin();
        _onExited();
    }

    private static AdminMenuNode? FindFirstLeaf(IEnumerable<AdminMenuNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Children.Count == 0 && !string.Equals(node.Key, AdminMenuTreeBuilder.KeyPosReturn, StringComparison.Ordinal))
            {
                return node;
            }

            var child = FindFirstLeaf(node.Children);
            if (child is not null)
            {
                return child;
            }
        }

        return null;
    }
}
