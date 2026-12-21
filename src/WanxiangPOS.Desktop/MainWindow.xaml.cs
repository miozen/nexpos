using System.Windows;
using WanxiangPOS.Application.Inventory;
using WanxiangPOS.Application.Members;
using WanxiangPOS.Application.Pos;
using WanxiangPOS.Application.System;
using WanxiangPOS.Desktop.Inventory;
using WanxiangPOS.Desktop.Members;
using WanxiangPOS.Desktop.Pos;
using WanxiangPOS.Desktop.Shell;
using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Domain.System;

namespace WanxiangPOS.Desktop;

public partial class MainWindow : Window
{
    private readonly PosDisplayState _displayState;
    private readonly BackupOperationService _backupOperationService;
    private readonly AuthenticationService _authenticationService;
    private readonly WanxiangPOS.Application.Goods.GoodsManagementService _goodsService;
    private readonly InventoryManagementService _inventoryService;
    private readonly MemberManagementService _memberService;
    private readonly PosCashierService _cashierService;
    private readonly SuspendedCartStore _suspendedCartStore;
    private readonly OrderQueryService _orderQueryService;
    private readonly OrderRefundService _orderRefundService;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly UserManagementService _userService;
    private readonly RoleManagementService _roleService;
    private readonly StoreConfigService _storeConfigService;
    private readonly CustomerDisplayConfigService _displayConfigService;
    private readonly CurrentUserSession _currentUser;
    private readonly Action _refreshDisplay;
    private readonly Action _toggleCustomerPreview;
    private readonly Action _onLogout;

    public MainWindow(
        PosDisplayState displayState,
        BackupOperationService backupOperationService,
        AuthenticationService authenticationService,
        WanxiangPOS.Application.Goods.GoodsManagementService goodsService,
        InventoryManagementService inventoryService,
        MemberManagementService memberService,
        PosCashierService cashierService,
        SuspendedCartStore suspendedCartStore,
        OrderQueryService orderQueryService,
        OrderRefundService orderRefundService,
        ReceiptPrintCoordinator receiptPrint,
        UserManagementService userService,
        RoleManagementService roleService,
        StoreConfigService storeConfigService,
        CustomerDisplayConfigService displayConfigService,
        CurrentUserSession currentUser,
        Action refreshDisplay,
        Action toggleCustomerPreview,
        Action onLogout)
    {
        InitializeComponent();
        _displayState = displayState;
        _backupOperationService = backupOperationService;
        _authenticationService = authenticationService;
        _goodsService = goodsService;
        _inventoryService = inventoryService;
        _memberService = memberService;
        _cashierService = cashierService;
        _suspendedCartStore = suspendedCartStore;
        _orderQueryService = orderQueryService;
        _orderRefundService = orderRefundService;
        _receiptPrint = receiptPrint;
        _userService = userService;
        _roleService = roleService;
        _storeConfigService = storeConfigService;
        _displayConfigService = displayConfigService;
        _currentUser = currentUser;
        _refreshDisplay = refreshDisplay;
        _toggleCustomerPreview = toggleCustomerPreview;
        _onLogout = onLogout;
        DataContext = _displayState;
        RefreshAuthState();
    }

    public void RefreshAuthState()
    {
        var user = _currentUser.Current;
        CurrentUserText.Text = user is null ? "未登录（诊断冒烟模式）" : $"当前用户：{user.DisplayName}（{user.Username}）";
        CurrentRoleText.Text = user is null
            ? "业务菜单按登录权限开放"
            : user.IsAdmin
                ? "角色：系统管理员（拥有全部权限）"
                : user.MustChangePassword
                    ? "角色：普通员工 · 请先修改密码"
                    : "角色：普通员工";

        var authenticated = user is not null;
        CashierButton.Visibility = authenticated && MenuPermissionPolicy.CanCashier(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        OrderButton.Visibility = authenticated && MenuPermissionPolicy.CanManageOrders(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        GoodsButton.Visibility = authenticated && MenuPermissionPolicy.CanManageGoods(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        InventoryButton.Visibility = authenticated && MenuPermissionPolicy.CanManageInventory(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        MemberButton.Visibility = authenticated && MenuPermissionPolicy.CanManageMembers(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        EmployeeButton.Visibility = authenticated && MenuPermissionPolicy.CanManageUsers(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RoleButton.Visibility = authenticated && MenuPermissionPolicy.CanManageRoles(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        StoreButton.Visibility = authenticated && MenuPermissionPolicy.CanManageStore(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        BackupButton.Visibility = authenticated && MenuPermissionPolicy.CanBackup(_currentUser)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ChangePasswordButton.Visibility = authenticated ? Visibility.Visible : Visibility.Collapsed;
        LogoutButton.Visibility = authenticated ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRefreshMonitorClick(object sender, RoutedEventArgs e)
        => _refreshDisplay();

    private void OnToggleCustomerPreviewClick(object sender, RoutedEventArgs e)
        => _toggleCustomerPreview();

    private void OnCashierClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new PosCheckoutWindow(
            _cashierService, _goodsService, _memberService, _displayState, _suspendedCartStore,
            _receiptPrint, _orderQueryService, _orderRefundService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnOrderClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new OrderManagementWindow(_orderQueryService, _orderRefundService, _receiptPrint) { Owner = this }.ShowDialog();
    }

    private void OnGoodsClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new GoodsManagementWindow(_goodsService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnInventoryClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new InventoryManagementWindow(_inventoryService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnMemberClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new MemberManagementWindow(_memberService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnEmployeeClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new UserManagementWindow(_userService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnRoleClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new RoleManagementWindow(_roleService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnStoreClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        new StoreConfigWindow(_storeConfigService, _displayConfigService, _currentUser) { Owner = this }.ShowDialog();
    }

    private void OnChangePasswordClick(object sender, RoutedEventArgs e)
    {
        var user = _currentUser.Current;
        if (user is null)
        {
            GuardAuthenticated();
            return;
        }

        new ChangePasswordWindow(_authenticationService, user.Id, forced: user.MustChangePassword)
        {
            Owner = this
        }.ShowDialog();
        RefreshAuthState();
    }

    private void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        _authenticationService.Logout();
        RefreshAuthState();
        _onLogout();
    }

    private async void OnCreateBackupClick(object sender, RoutedEventArgs e)
    {
        GuardAuthenticated();
        BackupButton.IsEnabled = false;
        try
        {
            var result = await _backupOperationService.CreateManualBackupAsync();
            ActionStatusText.Text = $"热备成功：{result.ArchivePath}（包含 {result.Manifest.Files.Count} 个校验文件）";
        }
        catch (BusinessException ex)
        {
            ActionStatusText.Text = $"热备失败：{ex.Message}";
        }
        catch (Exception ex)
        {
            ActionStatusText.Text = $"热备失败：{ex.Message}";
        }
        finally
        {
            BackupButton.IsEnabled = true;
        }
    }

    private void GuardAuthenticated()
    {
        try
        {
            _currentUser.EnsureAuthenticated();
        }
        catch (BusinessException)
        {
            ActionStatusText.Text = "请先登录后再执行业务操作。";
            _onLogout();
        }
    }
}
