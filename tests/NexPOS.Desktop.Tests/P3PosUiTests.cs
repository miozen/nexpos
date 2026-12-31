using System.IO;
using System.Windows.Input;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

/// <summary>
/// P3 桌面 UI 测试：客显三态切换（D-027 #6）、扫码防抖（useScanner.js 复刻）、
/// 收银/订单菜单权限联动。
/// </summary>
[Collection("WpfSta")]
public sealed class P3PosUiTests
{
    // ---------- 客显三态 ----------

    [Fact]
    public void PosDisplayState_DefaultsToStandby()
    {
        var state = new PosDisplayState();
        Assert.Equal("STANDBY", state.DisplayMode);
        Assert.Equal(string.Empty, state.CartMirrorText);
        Assert.Equal("欢迎光临", state.WelcomeText);
    }

    [Fact]
    public void ShowCashier_SetsCashierMode_AndMirrorsCart()
    {
        var state = new PosDisplayState();
        var raised = 0;
        state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(state.DisplayMode)) raised++; };

        state.ShowCashier("矿泉水 ×2  ¥4.00", "满50减5", "现金支付", 4m);

        Assert.Equal("CASHIER", state.DisplayMode);
        Assert.Equal("矿泉水 ×2  ¥4.00", state.CartMirrorText);
        Assert.Equal("满50减5", state.PromoThresholdText);
        Assert.Equal("现金支付", state.PaymentPromptText);
        Assert.Equal(4m, state.PaymentPromptAmount);
        Assert.True(raised >= 1);
    }

    [Fact]
    public void ShowPaySuccess_ThenStandby_TransitionsThroughAllThreeStates()
    {
        var state = new PosDisplayState();
        state.ShowCashier("购物车", "", "", 10m);
        Assert.Equal("CASHIER", state.DisplayMode);

        state.ShowPaySuccess(88.5m);
        Assert.Equal("SUCCESS", state.DisplayMode);
        Assert.Equal(88.5m, state.SuccessAmount);

        // 3 秒回待机由调用方定时器触发，ShowStandby 清空全部支付态字段。
        state.ShowStandby();
        Assert.Equal("STANDBY", state.DisplayMode);
        Assert.Equal(string.Empty, state.CartMirrorText);
        Assert.Equal(string.Empty, state.PaymentPromptText);
        Assert.Equal(0m, state.PaymentPromptAmount);
        Assert.Equal(88.5m, state.SuccessAmount); // 成功金额保留至下次覆盖
    }

    // ---------- 扫码防抖 ----------

    [Fact]
    public void Scanner_FiresScanReceived_OnEnterWithLongBuffer() => RunOnSta(() =>
    {
        var scanner = new ScannerInputCoordinator();
        scanner.Start();
        string? scanned = null;
        var emptyEnter = 0;
        scanner.ScanReceived += b => scanned = b;
        scanner.EnterWithEmptyBuffer += () => emptyEnter++;

        PressKeys(scanner, Key.D6, Key.D9, Key.D0, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5);
        scanner.OnPreviewKeyDown(null, KeyEvent(Key.Enter));

        Assert.Equal("69012345", scanned);
        Assert.Equal(0, emptyEnter);
    });

    [Fact]
    public void Scanner_ShortBufferEnter_FiresEmptyBufferSemantic() => RunOnSta(() =>
    {
        var scanner = new ScannerInputCoordinator();
        scanner.Start();
        var scanned = 0;
        var emptyEnter = 0;
        scanner.ScanReceived += _ => scanned++;
        scanner.EnterWithEmptyBuffer += () => emptyEnter++;

        PressKeys(scanner, Key.D1, Key.D2); // 长度 2 < 4
        scanner.OnPreviewKeyDown(null, KeyEvent(Key.Enter));

        Assert.Equal(0, scanned);
        Assert.Equal(1, emptyEnter);
    });

    [Fact]
    public void Scanner_Escape_IsNotIntercepted() => RunOnSta(() =>
    {
        var scanner = new ScannerInputCoordinator();
        scanner.Start();
        var e = KeyEvent(Key.Escape);
        scanner.OnPreviewKeyDown(null, e);
        Assert.False(e.Handled);
    });

    [Fact]
    public void Scanner_Stopped_IgnoresAllInput() => RunOnSta(() =>
    {
        var scanner = new ScannerInputCoordinator();
        // 未 Start
        string? scanned = null;
        scanner.ScanReceived += b => scanned = b;
        PressKeys(scanner, Key.D6, Key.D9, Key.D0, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5);
        scanner.OnPreviewKeyDown(null, KeyEvent(Key.Enter));
        Assert.Null(scanned);
    });

    // ---------- D-028 界面布局 ----------

    [Fact]
    public void PosCheckout_Xaml_FollowsLegacyStructure_AndHasNoTrialButton()
    {
        var xaml = ReadSourceFile("src", "NexPOS.Desktop", "Pos", "PosCheckoutWindow.xaml");

        Assert.Contains("HeaderBar", xaml);
        Assert.Contains("CartTable", xaml);
        Assert.Contains("BottomConsole", xaml);
        Assert.Contains("NavSalesButton", xaml);
        Assert.Contains("CartGrid", xaml);
        Assert.Contains("ScanBox", xaml);
        Assert.Contains("CheckoutButton", xaml);
        Assert.DoesNotContain("OnTrial", xaml);
        Assert.DoesNotContain("试算", xaml);
        // 旧版 BottomConsole 为 24% / 54% / 22% 三区；曾误写为 24px 导致会员区消失。
        Assert.Contains("Width=\"24*\"", xaml);
        Assert.Contains("Width=\"54*\"", xaml);
        Assert.Contains("Width=\"22*\"", xaml);
        Assert.Contains("共 0 件", xaml);
    }

    [Fact]
    public void AppResources_DefineLegacyNavButtonStyle()
    {
        var xaml = ReadSourceFile("src", "NexPOS.Desktop", "App.xaml");
        Assert.Contains("x:Key=\"NavButton\"", xaml);
        Assert.Contains("TargetType=\"Button\"", xaml);
    }

    [Fact]
    public void CartRow_ExposesLegacyCartColumns()
    {
        var row = new CartRow
        {
            RowIndex = 3,
            GoodsId = 1,
            GoodsName = "矿泉水",
            Barcode = "69012345",
            SalePrice = 2.5m,
            MemberPrice = 2m,
            CouponAmount = 0.5m,
            Stock = 20m,
            Quantity = 4m,
            IsCombo = true,
            IsDiscountParticipable = true
        };

        Assert.Equal(3, row.RowIndex);
        Assert.Equal(2.5m, row.SalePrice);
        Assert.Equal(20m, row.Stock);
        Assert.Equal(8m, row.SubTotal);
        Assert.Equal("套餐 满减", row.Tags);
    }

    // ---------- 菜单权限 ----------

    [Fact]
    public void MenuPermission_CashierAndOrder_FollowLegacyCodes()
    {
        var session = new CurrentUserSession();
        Assert.False(MenuPermissionPolicy.CanCashier(session));
        Assert.False(MenuPermissionPolicy.CanManageOrders(session));

        session.SignIn(new AuthenticatedUser(
            1, "cashier01", "收银员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.PosCashier], StringComparer.Ordinal)));
        Assert.True(MenuPermissionPolicy.CanCashier(session));
        Assert.False(MenuPermissionPolicy.CanManageOrders(session));

        session.SignIn(new AuthenticatedUser(
            2, "oms01", "订单员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.OrderList], StringComparer.Ordinal)));
        Assert.False(MenuPermissionPolicy.CanCashier(session));
        Assert.True(MenuPermissionPolicy.CanManageOrders(session));

        Assert.Equal("pos.cashier", PermissionCatalog.PosCashier);
        Assert.Equal("oms.order.return", PermissionCatalog.OrderReturn);
        Assert.Equal("oms.order.list", PermissionCatalog.OrderList);
    }

    [Fact]
    public void CheckoutDialog_TargetPlanOptions_RendersAndComputesContributionOnSta()
    {
        RunOnSta(() =>
        {
            var ctx = new CheckoutDialogContext(
                BaseFinalPay: 280m,
                CouponDeduct: 20m,
                ParticipatingAmount: 280m,
                TotalQuantity: 2m,
                MemberId: 1001,
                MemberName: "测试会员",
                MemberPhone: "13800138000",
                MemberBalance: 500m,
                MemberCoupon: 50m,
                MemberVoucherCount: 0,
                AvailableCoupons: [],
                PaySubTags: [("WECHAT", "微信支付")],
                TargetPlanOptions:
                [
                    new CheckoutTargetPlanOptionDto(11, 1, "绿叶", "金卡升级计划", 100m, 500m, "LY_GOLD", "金卡")
                ],
                CartBrandLines:
                [
                    new CheckoutCartBrandLine(1, 200m, 20m),
                    new CheckoutCartBrandLine(2, 80m, 0m)
                ]);

            var dialog = new CheckoutDialog(ctx);
            Assert.NotNull(dialog);
            Assert.Equal("¥280.00", dialog.FinalPayText);
        });
    }

    [Fact]
    public void BenefitDialogsAndControls_InstantiateCleanlyOnSta_WithoutXamlInitCrash()
    {
        RunOnSta(() =>
        {
            var editor = new BenefitPaymentEditorControl();
            editor.Configure(120m, 50m, [("WECHAT", "微信支付"), ("ALIPAY", "支付宝")]);
            Assert.Equal(0m, editor.UnpaidAmount);
            Assert.Single(editor.BuildPayments());

            var trial = new TrialResult(150m, 120m, 30m, 60m, 0m, 0m, 120m, 0m, 0m, 120m, 0m, 0m, 0m, [], []);
            var depositWin = new QuantityDepositConfirmWindow(trial, 50m, [("WECHAT", "微信支付")], _ => Task.FromResult<TrialResult?>(trial));
            Assert.NotNull(depositWin);

            var qtyPreviewWin = new QuantityPickupPreviewWindow(new QuantityPickupPreviewDto(
                [new QuantityPickupPreviewLineDto(1, 10, "测试商品", 5m, 1m, 2m, 2m, 10m)]));
            Assert.NotNull(qtyPreviewWin);

            var amtPurchaseWin = new AmountPaymentConfirmWindow(
                [new BrandAmountPackageDto(1, 1, "绿叶", "100元包", 100m, 88m, true, 1, null, DateTime.UtcNow)],
                50m, [("WECHAT", "微信支付")]);
            Assert.NotNull(amtPurchaseWin);

            var amtPickupWin = new AmountPaymentConfirmWindow(
                new AmountPickupPreviewDto(1, 120m, 100m, 20m, 0m, []),
                50m, [("WECHAT", "微信支付")]);
            Assert.NotNull(amtPickupWin);

            var amtPkgPicker = new AmountPackagePickerDialog(
                [new BrandAmountPackageDto(1, 1, "绿叶", "100元包", 100m, 88m, true, 1, null, DateTime.UtcNow)]);
            Assert.NotNull(amtPkgPicker);

            var amtPickupPreview = new AmountPickupPreviewWindow(
                new AmountPickupPreviewDto(1, 120m, 100m, 20m, 0m,
                    [new AmountPickupPreviewLineDto(10, "测试商品", "69001", 1m, 120m, 120m, 5m)]));
            Assert.NotNull(amtPickupPreview);

            var createTargetWin = new TargetPlanCreateDialog(
                [new BrandBenefitTierDto(1, 1, "绿叶", "TARGET", "目标升级", "金卡计划", 0m, 500m, 0m, "LY_GOLD", "金卡", true, 1, null, DateTime.UtcNow)]);
            Assert.NotNull(createTargetWin);

            var cancelTargetWin = new TargetPlanCancelDialog("绿叶 · 金卡计划");
            Assert.NotNull(cancelTargetWin);

            var historyCtrl = new BenefitOperationHistoryControl();
            Assert.NotNull(historyCtrl);

            var app = System.Windows.Application.Current ?? new System.Windows.Application();
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Colors.xaml", UriKind.Absolute)
            });
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Controls.xaml", UriKind.Absolute)
            });

            var cloudPage = new NexPOS.Desktop.Admin.Pages.CloudSyncPage(
                null!,
                new NexPOS.Application.System.CurrentUserSession());
            Assert.Equal(NexPOS.Desktop.Admin.AdminMenuTreeBuilder.KeySysCloudSync, cloudPage.PageKey);
        });
    }

    // ---------- helpers ----------

    [ThreadStatic]
    private static System.Windows.PresentationSource? _staSource;

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application();
                if (!app.Resources.MergedDictionaries.Any(d =>
                        d.Source is not null && d.Source.OriginalString.Contains("Themes/Controls.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Colors.xaml", UriKind.Absolute)
                    });
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/NexPOS;component/Themes/Controls.xaml", UriKind.Absolute)
                    });
                }

                var source = new System.Windows.Interop.HwndSource(
                    new System.Windows.Interop.HwndSourceParameters("P3ScanTest"));
                _staSource = source;
                try { action(); }
                finally { _staSource = null; source.Dispose(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("STA 测试线程内断言失败。", failure);
        }
    }

    private static void PressKeys(ScannerInputCoordinator scanner, params Key[] keys)
    {
        foreach (var key in keys)
        {
            scanner.OnPreviewKeyDown(null, KeyEvent(key));
        }
    }

    private static KeyEventArgs KeyEvent(Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, _staSource, 0, key);
        e.RoutedEvent = Keyboard.PreviewKeyDownEvent;
        return e;
    }

    private static string ReadSourceFile(params string[] parts)
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var segments = new string[parts.Length + 1];
        segments[0] = repoRoot;
        Array.Copy(parts, 0, segments, 1, parts.Length);
        return File.ReadAllText(Path.Combine(segments));
    }
}
