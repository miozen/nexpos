using System.Windows;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Desktop.Admin.Pages;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

/// <summary>
/// R3.0 全局 UI 框架测试：独立后台会话隔离、多级导航权限过滤、页面状态存储、
/// 分页组件、收银焦点/快捷键/数据核对保护及星云蓝紫 XAML 资源加载。
/// </summary>
[Collection("WpfSta")]
public sealed class R30GlobalUiFrameworkTests
{
    [Fact]
    public void CurrentUserSession_AdminScope_IsStrictlyIsolatedFromCashierSession()
    {
        var session = new CurrentUserSession();
        var cashier = new AuthenticatedUser(
            10, "cashier01", "收银员小王", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.PosCashier], StringComparer.Ordinal));
        var admin = new AuthenticatedUser(
            1, "admin", "店长管理员", IsAdmin: true, MustChangePassword: false,
            Permissions: new HashSet<string>(PermissionCatalog.AllCodes, StringComparer.Ordinal));

        session.SignIn(cashier);
        Assert.Equal("cashier01", session.Current?.Username);
        Assert.False(session.IsAdminSessionActive);
        Assert.False(session.HasPermission(PermissionCatalog.MemberDelete));

        // 管理员 B 二次登录后，收银员 A 权限保持不变
        session.SignInAdmin(admin);
        Assert.True(session.IsAdminSessionActive);
        Assert.Equal("cashier01", session.Current?.Username);
        Assert.Equal("cashier01", session.CashierUser?.Username);
        Assert.False(session.HasPermission(PermissionCatalog.MemberDelete));

        // 后台作用域内使用管理员 B 身份与权限
        using (session.BeginAdminScope())
        {
            Assert.Equal("admin", session.Current?.Username);
            Assert.True(session.HasPermission(PermissionCatalog.MemberDelete));
        }

        // 离开后台作用域后立即恢复收银员 A
        Assert.Equal("cashier01", session.Current?.Username);
        Assert.False(session.HasPermission(PermissionCatalog.MemberDelete));

        // 退出后台后立即释放管理员 B，后台作用域不再回退到收银员 A
        session.SignOutAdmin();
        Assert.False(session.IsAdminSessionActive);
        Assert.Equal("cashier01", session.CashierUser?.Username);

        using (session.BeginAdminScope())
        {
            Assert.Null(session.Current);
            Assert.False(session.HasPermission(PermissionCatalog.PosCashier));
            Assert.Throws<BusinessException>(() => session.EnsureAuthenticated());
            Assert.Throws<BusinessException>(() => session.EnsurePermission(PermissionCatalog.PosCashier));
        }
    }

    [Fact]
    public void AdminMenuTree_FollowsLegacyBaseline_FiltersByAdminPermissions_AndExcludesTenant()
    {
        var session = new CurrentUserSession();
        var fullAdmin = new AuthenticatedUser(
            1, "admin", "管理员", IsAdmin: true, MustChangePassword: false,
            Permissions: new HashSet<string>(PermissionCatalog.AllCodes, StringComparer.Ordinal));
        session.SignInAdmin(fullAdmin);

        var tree = AdminMenuTreeBuilder.Build(session);
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyMemberProfile));
        Assert.True(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyMemberRank)?.IsImplemented);
        Assert.True(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyMemberLog)?.IsImplemented);
        Assert.True(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyMemberStatus)?.IsImplemented);
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyGoodsList));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeySalesOrders));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeyStockInbound));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeySysUsers));
        Assert.Null(AdminMenuTreeBuilder.FindByKey(tree, "sys-tenant"));

        // 仅授予会员查看权限的后台账号只能看到会员分组（及公共入口），看不到用户管理/商品管理
        var memberViewer = new AuthenticatedUser(
            2, "member_ops", "会员专员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.MemberView], StringComparer.Ordinal));
        session.SignInAdmin(memberViewer);

        var restricted = AdminMenuTreeBuilder.Build(session);
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(restricted, AdminMenuTreeBuilder.KeyMemberProfile));
        Assert.Null(AdminMenuTreeBuilder.FindByKey(restricted, AdminMenuTreeBuilder.KeySysUsers));
        Assert.Null(AdminMenuTreeBuilder.FindByKey(restricted, AdminMenuTreeBuilder.KeyGoodsList));
    }

    [Fact]
    public void AdminMenuTree_SupportsThreeLevelHierarchyAndClearSelection()
    {
        var root = new AdminMenuNode { Key = "lvl1", Title = "一级" };
        var lvl2 = new AdminMenuNode { Key = "lvl2", Title = "二级" };
        var lvl3 = new AdminMenuNode { Key = "lvl3", Title = "三级", IsSelected = true };
        lvl2.Children.Add(lvl3);
        root.Children.Add(lvl2);

        var found = AdminMenuTreeBuilder.FindByKey([root], "lvl3");
        Assert.Same(lvl3, found);

        AdminMenuTreeBuilder.ClearSelection([root]);
        Assert.False(lvl3.IsSelected);
    }

    [Fact]
    public void AdminWorkspaceStateStore_RetainsAndClearsPageState()
    {
        var store = new AdminWorkspaceStateStore();
        var state = new MemberProfilePageState("林", 2, 50, "updateTime", "desc");
        store.Set(AdminMenuTreeBuilder.KeyMemberProfile, state);

        var restored = store.Get<MemberProfilePageState>(AdminMenuTreeBuilder.KeyMemberProfile);
        Assert.Equal(state, restored);

        store.Clear();
        Assert.Null(store.Get<MemberProfilePageState>(AdminMenuTreeBuilder.KeyMemberProfile));
    }

    [Fact]
    public void PosShortcutPolicy_ProtectsSpaceCheckoutFocusAndCartReconciliation()
    {
        Assert.True(PosShortcutPolicy.CanTriggerSpaceCheckout(
            isWindowActive: true, isModalOrAdminOpen: false, isCheckoutInProgress: false,
            isScanBoxFocused: true, isOtherTextInputFocused: false, scanText: ""));

        // 模态弹窗/后台打开、结算进行中、扫码框有文本、或其他输入框聚焦时均禁止触发空格收款
        Assert.False(PosShortcutPolicy.CanTriggerSpaceCheckout(true, true, false, true, false, ""));
        Assert.False(PosShortcutPolicy.CanTriggerSpaceCheckout(true, false, true, true, false, ""));
        Assert.False(PosShortcutPolicy.CanTriggerSpaceCheckout(true, false, false, true, false, "6901"));
        Assert.False(PosShortcutPolicy.CanTriggerSpaceCheckout(true, false, false, false, true, ""));

        Assert.False(PosShortcutPolicy.ShouldRestoreScanFocus(true, false, isEditingQuantity: true));
        Assert.True(PosShortcutPolicy.ShouldRestoreScanFocus(true, false, isEditingQuantity: false));

        var cart = new List<CartRow>
        {
            new() { GoodsId = 1, GoodsName = "洁面乳", SalePrice = 20m, Stock = 10m, Quantity = 1m },
            new() { GoodsId = 2, GoodsName = "旧款牙膏", SalePrice = 12m, Stock = 5m, Quantity = 1m }
        };
        var latest = new Dictionary<long, (decimal SalePrice, decimal Stock, bool IsOnSale)>
        {
            [1] = (25m, 8m, true),
            [2] = (12m, 5m, false)
        };

        var report = PosShortcutPolicy.ReconcileCartWithCatalog(cart, latest);
        Assert.True(report.HasAnyChange);
        Assert.Equal(1, report.PriceChangedCount);
        Assert.Equal(1, report.StockChangedCount);
        Assert.Single(report.OffShelfGoodsNames);
        Assert.Equal(25m, cart[0].SalePrice);
        Assert.Equal(8m, cart[0].Stock);
    }

    [Fact]
    public void NebulaThemeAndSharedControls_LoadCleanlyInSta() => RunOnSta(() =>
    {
        var colors = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Colors.xaml", UriKind.Absolute)
        };
        var controls = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Controls.xaml", UriKind.Absolute)
        };

        Assert.True(colors.Contains("BrandPrimaryBrush"));
        Assert.True(colors.Contains("PosDarkSurfaceBrush"));
        Assert.True(colors.Contains("AdminBackgroundBrush"));
        Assert.True(colors.Contains("TableHeaderBrush"));
        Assert.True(colors.Contains("NavSelectedBrush"));
        Assert.True(controls.Contains("PrimaryButton"));
        Assert.True(controls.Contains("AppDataGrid"));
        Assert.True(controls.Contains("AppComboBox"));
        Assert.True(controls.Contains("AppTextBox"));
        Assert.True(controls.Contains("AppContextMenu"));
        Assert.True(controls.Contains("AppMenuItem"));

        var appResources = System.Windows.Application.Current!.Resources;
        appResources.MergedDictionaries.Add(colors);
        appResources.MergedDictionaries.Add(controls);

        var textBox = new System.Windows.Controls.TextBox
        {
            Style = (Style)controls["AppTextBox"]
        };
        Assert.True(InputBehaviors.GetSelectAllOnFocus(textBox));

        var pager = new PaginationBar();
        Assert.Equal(50, pager.PageSize);
        pager.Update(1, 50, 4);
        Assert.Equal(1, pager.TotalPages);
        Assert.Equal(Visibility.Collapsed, pager.Visibility);
        pager.Update(2, 50, 125);
        Assert.Equal(2, pager.CurrentPage);
        Assert.Equal(3, pager.TotalPages);
        Assert.Equal(Visibility.Visible, pager.Visibility);

        var banner = new FeedbackBanner();
        banner.Show(FeedbackLevel.Success, "操作成功");
        Assert.Equal(Visibility.Visible, banner.Visibility);
        banner.Hide();
        Assert.Equal(Visibility.Collapsed, banner.Visibility);

        var overlay = new StateOverlay();
        overlay.ShowEmpty("暂无数据");
        Assert.Equal(Visibility.Visible, overlay.Visibility);

        var placeholder = new UnmigratedModulePage("test", "测试模块", "R3.6", "尚未迁移");
        Assert.False(placeholder.HasUnsavedChanges);

        // R3.5 回归断言：收款弹窗在大额订单下必须正常构造，不得在 XAML 初始化阶段抛 NullReferenceException
        var checkoutDialog = new CheckoutDialog(12888.50m, 0L);
        Assert.Equal("¥12,888.50", checkoutDialog.FinalPayText);

        // R3.6 回归断言：全部 5 个 R3.6 业务弹窗与星云确认弹窗在主题资源下必须正常构造，不得因缺失 StaticResource 崩溃
        var session = new CurrentUserSession();
        var rechargeWin = new NexPOS.Desktop.Members.MemberRechargeWindow(null!, session, 1L, "林清韵", "13800138001", 500m, 200m, 3);
        Assert.Equal("会员资产办理", rechargeWin.Title);
        var auditWin = new NexPOS.Desktop.Members.RechargeOrderDetailWindow(null!, session, "RC202612240001");
        Assert.Equal("充值单据详情与红冲", auditWin.Title);
        var confirmWin = new NebulaConfirmDialog("红冲确认", "确认执行红冲？", "执行红冲", isDanger: true);
        Assert.Equal("红冲确认", confirmWin.Title);
        var tierWin = new NexPOS.Desktop.Members.BenefitTierEditorWindow(null!, null!, session);
        Assert.Equal("新增权益档位", tierWin.Title);
        var pkgWin = new NexPOS.Desktop.Members.AmountPackageEditorWindow(null!, null!, session);
        Assert.Equal("新增金额权益包", pkgWin.Title);
        var actionWin = new NexPOS.Desktop.Members.MemberBenefitActionWindow(
            NexPOS.Desktop.Members.MemberBenefitActionKind.PurchaseQuantity, null!, null!, null!, session);
        Assert.Equal("办理会员数量权益", actionWin.Title);

        // R3.7 回归断言：满减券规则编辑窗与批量发券窗在主题资源下正常构造
        var ruleWin = new NexPOS.Desktop.Marketing.CouponRuleEditorWindow(null!, session);
        Assert.Equal("新增满减券规则", ruleWin.Title);
        var batchWin = new NexPOS.Desktop.Marketing.BatchIssueVoucherWindow(null!, null!, session);
        Assert.Equal("批量发放满减券", batchWin.Title);

        // UAT 回归断言：打印配置页、客显配置页、真实客显副屏窗口构造不得触发 InitializeComponent 空引用
        var printPage = new NexPOS.Desktop.Admin.Pages.PrintConfigPage(null!, null!, session);
        Assert.Equal(NexPOS.Desktop.Admin.AdminMenuTreeBuilder.KeySysPrintConfig, printPage.PageKey);
        var displayPage = new NexPOS.Desktop.Admin.Pages.CustomerDisplayConfigPage(null!, session, new NexPOS.Desktop.Pos.PosDisplayState());
        Assert.Equal(NexPOS.Desktop.Admin.AdminMenuTreeBuilder.KeySysCustomerDisplay, displayPage.PageKey);
        var customerWin = new NexPOS.Desktop.CustomerDisplayWindow(new NexPOS.Desktop.Pos.PosDisplayState(), isManualPreview: false);
        Assert.False(customerWin.ShowInTaskbar);
    });

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("STA UI 资源验证失败。", failure);
        }
    }
}
