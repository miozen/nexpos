using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Desktop.Admin.Pages;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// D-028：按旧版 index.vue 的信息架构重写收银台。
/// 顶部 HeaderBar 导航 + 中部全宽 CartTable + 底部三区 BottomConsole；
/// 取消独立“试算”按钮，购物车/会员/数量变化后自动防抖计价，支付方式只在收款弹窗录入。
/// </summary>
public partial class PosCheckoutWindow : Window
{
    private sealed record GoodsListItem(
        long Id, long? BrandId, long? CategoryId, string? CategoryName,
        string Barcode, string Name, decimal SalePrice, decimal Stock,
        bool IsCombo, bool IsDiscountParticipable, string? MnemonicCode = null)
    {
        private static readonly Brush OkBg = Freeze(236, 253, 245);
        private static readonly Brush OkBorder = Freeze(167, 243, 208);
        private static readonly Brush OkFg = Freeze(5, 150, 105);
        private static readonly Brush ZeroBg = Freeze(254, 242, 242);
        private static readonly Brush ZeroBorder = Freeze(254, 202, 202);
        private static readonly Brush ZeroFg = Freeze(220, 38, 38);

        private static Brush Freeze(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public string DisplayName => $"{Name}  ({Barcode})  ¥{SalePrice:N2}  存: {Stock:N0}";
        public string BarcodeBracket => $"({Barcode})";
        public string PriceText => $"¥{SalePrice:N2}";
        public string StockBadgeText => $"存: {Stock:0}";
        public Brush StockBadgeBg => Stock <= 0m ? ZeroBg : OkBg;
        public Brush StockBadgeBorder => Stock <= 0m ? ZeroBorder : OkBorder;
        public Brush StockBadgeFg => Stock <= 0m ? ZeroFg : OkFg;
    }

    private sealed record BoundMember(
        long Id, string Name, string Phone, string LevelDesc,
        IReadOnlyList<string> LevelBadges,
        decimal Balance, decimal Coupon, int VoucherCount,
        Dictionary<string, string> BrandLevels);

    private readonly PosCashierService _cashier;
    private readonly GoodsManagementService _goodsService;
    private readonly MemberManagementService _memberService;
    private readonly PosDisplayState _displayState;
    private readonly SuspendedCartStore _suspendedStore;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly OrderQueryService _orderQueryService;
    private readonly OrderRefundService _orderRefundService;
    private readonly CurrentUserSession _currentUser;
    private readonly InventoryManagementService? _inventoryService;
    private readonly MemberAssetBenefitService? _assetService;
    private readonly MarketingCouponService? _marketingService;
    private readonly FinanceAnalyticsService? _financeService;
    private readonly SystemDictService? _dictService;
    private readonly Action? _onOpenAdminWorkbench;
    private readonly Action? _onSwitchCashier;
    private readonly ScannerInputCoordinator _scanner;
    private readonly ObservableCollection<CartRow> _cart = [];
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _trialTimer;
    private readonly DispatcherTimer _suggestionTimer;

    private List<GoodsListItem> _goodsList = [];
    private List<GoodsListItem> _suggestions = [];
    private TrialResult? _lastTrial;
    private BoundMember? _member;
    private int _trialGeneration;
    private int _suggestionGeneration;
    private bool _stockNoticeDismissed;
    private bool _isCheckoutInProgress;
    private bool _isModalOrAdminOpen;
    private string _displayOrderNo = string.Empty;

    public PosCheckoutWindow(
        PosCashierService cashier,
        GoodsManagementService goodsService,
        MemberManagementService memberService,
        PosDisplayState displayState,
        SuspendedCartStore suspendedStore,
        ReceiptPrintCoordinator receiptPrint,
        OrderQueryService orderQueryService,
        OrderRefundService orderRefundService,
        CurrentUserSession currentUser,
        Action? onOpenAdminWorkbench = null,
        Action? onSwitchCashier = null,
        InventoryManagementService? inventoryService = null,
        MemberAssetBenefitService? assetService = null,
        MarketingCouponService? marketingService = null,
        FinanceAnalyticsService? financeService = null,
        SystemDictService? dictService = null)
    {
        InitializeComponent();
        PosVersionText.Text = Shell.AppVersionInfo.DisplayBadge;
        PosVersionBadge.ToolTip = Shell.AppVersionInfo.FullDisplayText;
        // 固定左对齐贴在搜索框正上方 6px，免疫不同电脑/触摸屏 Windows MenuDropAlignment 导致的左右偏移
        ScanSuggestions.CustomPopupPlacementCallback = (popupSize, _, _) =>
            [new System.Windows.Controls.Primitives.CustomPopupPlacement(
                new Point(0, -popupSize.Height - 6),
                System.Windows.Controls.Primitives.PopupPrimaryAxis.Vertical)];

        _cashier = cashier;
        _goodsService = goodsService;
        _memberService = memberService;
        _displayState = displayState;
        _suspendedStore = suspendedStore;
        _receiptPrint = receiptPrint;
        _orderQueryService = orderQueryService;
        _orderRefundService = orderRefundService;
        _currentUser = currentUser;
        _inventoryService = inventoryService;
        _assetService = assetService;
        _marketingService = marketingService;
        _financeService = financeService;
        _dictService = dictService;
        _onOpenAdminWorkbench = onOpenAdminWorkbench;
        _onSwitchCashier = onSwitchCashier;

        _scanner = new ScannerInputCoordinator();
        _scanner.ScanReceived += OnScanReceived;
        _scanner.EnterWithEmptyBuffer += OnEnterEmpty;
        PreviewKeyDown += OnPosWindowPreviewKeyDown;
        PreviewKeyDown += _scanner.OnPreviewKeyDown;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += OnClockTick;
        _trialTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _trialTimer.Tick += OnTrialTimerTick;
        _suggestionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _suggestionTimer.Tick += OnSuggestionTimerTick;

        CartGrid.ItemsSource = _cart;
        CartGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is ScrollViewer sv && sv.ScrollableHeight > 0.5)
            {
                _displayState.CartScrollRatio = Math.Clamp(sv.VerticalOffset / sv.ScrollableHeight, 0.0, 1.0);
            }
        }));
        Activated += (_, _) => _isModalOrAdminOpen = false;
        Closed += OnWindowClosed;
        Loaded += async (_, _) =>
        {
            _scanner.Start();
            _clockTimer.Start();
            OnClockTick(this, EventArgs.Empty);
            ResetDisplayOrderNo();
            UpdateSuspendCount();
            await RefreshGoodsAsync();
            ScanBox.Focus();
        };
    }

    // ---------- 初始化与顶部导航 ----------

    private async Task RefreshGoodsAsync()
    {
        try
        {
            var catalog = await _goodsService.GetCatalogAsync();
            _goodsList = catalog.Products
                .Where(x => string.Equals(x.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(x.Status))
                .Select(x => new GoodsListItem(
                    x.Id, x.BrandId, x.CategoryId, x.CategoryName, x.Barcode, x.Name,
                    x.SalePrice, x.Stock, x.IsCombo, x.IsDiscountParticipable, x.MnemonicCode))
                .ToList();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"刷新商品资料失败：{ex.Message}");
        }
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        var user = _currentUser.Current;
        CashierNameText.Text = user?.DisplayName ?? user?.Username ?? "—";
        ClockText.Text = now.ToString("HH:mm:ss");
        CurrentTimeText.Text = $"时  间: {now:yyyy-MM-dd HH:mm:ss}";
    }

    private void OnNavSales(object sender, RoutedEventArgs e)
    {
        try
        {
            _isModalOrAdminOpen = true;
            new PosSalesOrderWindow(_orderQueryService, _orderRefundService, _receiptPrint, _memberService, _dictService)
            {
                Owner = this
            }.ShowDialog();
            if (_cart.Count == 0) _displayState.ShowStandby();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnNavShift(object sender, RoutedEventArgs e)
    {
        if (_financeService is null) return;
        _isModalOrAdminOpen = true;
        try
        {
            var host = new Window
            {
                Title = "交接班对账单",
                Width = 1040,
                Height = 720,
                MinWidth = 960,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = (Brush)FindResource("AdminBackgroundBrush"),
                FontFamily = (FontFamily)FindResource("DefaultFont"),
                Content = new ShiftHandoverPage(_financeService, _currentUser, _receiptPrint) { Margin = new Thickness(12) }
            };
            host.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { ke.Handled = true; host.Close(); } };
            host.ShowDialog();
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private async void OnNavMemberAdd(object sender, RoutedEventArgs e)
    {
        _isModalOrAdminOpen = true;
        try
        {
            var catalog = await _memberService.GetCatalogAsync();
            var editor = new MemberEditorWindow(null, catalog) { Owner = this };
            if (editor.ShowDialog() == true && editor.Request is not null)
            {
                var newId = await _memberService.UpsertAsync(editor.Request);
                FeedbackBar.Show(FeedbackLevel.Success, $"已新增会员「{editor.Request.Name}」。");
                await RefreshBoundMemberByIdAsync(newId);
            }
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"新增会员失败：{ex.Message}");
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private async void OnNavRecharge(object sender, RoutedEventArgs e)
    {
        if (_assetService is null) return;

        // 顶部「会员充值」与左下角购物会员独立解耦：直接选择要充值的会员并打开充值弹窗，不改变当前购物的绑定会员
        _isModalOrAdminOpen = true;
        try
        {
            var picker = new MemberPickerDialog(_memberService)
            {
                Owner = this,
                Title = "选择充值会员"
            };
            if (picker.ShowDialog() != true || picker.SelectedMember is not { } picked)
            {
                return;
            }

            var dlg = new MemberRechargeWindow(
                _assetService, _currentUser,
                picked.Id, picked.Name, picked.Phone,
                picked.Balance, picked.Coupon, picked.VoucherCount,
                useCashierSession: true)
            {
                Owner = this
            };
            if (dlg.ShowDialog() == true)
            {
                // 仅当左下角恰好已绑定同一位会员时，顺带刷新其资产显示
                if (_member is not null && _member.Id == picked.Id)
                {
                    await RefreshBoundMemberByIdAsync(_member.Id);
                }
                FeedbackBar.Show(FeedbackLevel.Success, $"会员「{picked.Name}」充值成功，资产已更新。");
            }
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnNavBenefit(object sender, RoutedEventArgs e)
    {
        if (_assetService is null) return;
        _isModalOrAdminOpen = true;
        MemberBenefitPage? page = null;
        try
        {
            page = new MemberBenefitPage(
                _assetService, _memberService, _goodsService, _currentUser, new AdminWorkspaceStateStore(),
                orderQueryService: _orderQueryService, useCashierSession: true,
                cashierService: _cashier, dictService: _dictService)
            {
                Margin = new Thickness(12)
            };
            var host = new Window
            {
                Title = "会员权益办理",
                Width = 1080,
                Height = 680,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = (Brush)FindResource("AdminBackgroundBrush"),
                FontFamily = (FontFamily)FindResource("DefaultFont"),
                Content = page
            };
            host.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { ke.Handled = true; host.Close(); } };
            host.ShowDialog();
        }
        finally
        {
            page?.DisposePage();
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private async void OnNavRestock(object sender, RoutedEventArgs e)
    {
        if (_inventoryService is null) return;
        _isModalOrAdminOpen = true;
        InventoryDocPage? page = null;
        try
        {
            // 顶部「极速补货」联动后台完整多品采购入库页（InventoryDocPage），使用当前收银员会话权限，退出后实时刷新前台库存
            page = new InventoryDocPage(InventoryDocMode.Inbound, _inventoryService, _currentUser, useCashierSession: true)
            {
                Margin = new Thickness(12)
            };
            var host = new Window
            {
                Title = "极速采购入库",
                Width = 1100,
                Height = 700,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = (Brush)FindResource("AdminBackgroundBrush"),
                FontFamily = (FontFamily)FindResource("DefaultFont"),
                Content = page
            };
            host.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { ke.Handled = true; host.Close(); } };
            host.ShowDialog();
            await RefreshAfterRestockAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"补货窗口异常：{ex.Message}");
        }
        finally
        {
            page?.DisposePage();
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private async void OnRowRestockClick(object sender, RoutedEventArgs e)
    {
        if (_inventoryService is null || sender is not Button { DataContext: CartRow row }) return;
        var deficit = (int)Math.Ceiling(Math.Max(1m, row.Quantity - row.Stock));
        _isModalOrAdminOpen = true;
        try
        {
            var dlg = new QuickRestockDialog(
                _inventoryService, row.GoodsId, row.GoodsName, row.Barcode, row.Stock, deficit)
            {
                Owner = this
            };
            if (dlg.ShowDialog() == true)
            {
                await RefreshAfterRestockAsync();
                FeedbackBar.Show(FeedbackLevel.Success, $"商品「{row.GoodsName}」补货成功，库存已刷新。");
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"快捷补货异常：{ex.Message}");
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private async Task RefreshAfterRestockAsync()
    {
        await RefreshGoodsAsync();
        var stockMap = _goodsList.ToDictionary(x => x.Id, x => x.Stock);
        foreach (var row in _cart)
        {
            if (stockMap.TryGetValue(row.GoodsId, out var latestStock))
            {
                row.Stock = latestStock;
            }
        }
        RefreshCart();
        ScheduleTrial();
    }

    private async Task RefreshBoundMemberByIdAsync(long memberId)
    {
        try
        {
            var list = await _memberService.ListMembersAsync(new MemberQuery(null, null, null, null, Page: 1, Size: 500));
            var m = list.Items.FirstOrDefault(x => x.Id == memberId);
            if (m is null) return;
            var badges = m.BrandLevelDesc.Select(kv => $"{kv.Key} {kv.Value}").ToList();
            var levelDesc = badges.Count > 0 ? string.Join("  ", badges) : "普通会员";
            _member = new BoundMember(
                m.Id, m.Name, m.Phone ?? string.Empty, levelDesc, badges,
                m.Balance, m.Coupon, m.VoucherCount,
                new Dictionary<string, string>(m.BrandLevels));
            UpdateMemberPanel();
            ScheduleTrial();
        }
        catch { }
    }

    private void OnCartAreaPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 点击购物车空白或非输入区时，主动释放数量框焦点并交还给扫码框
        if (e.OriginalSource is DependencyObject dep)
        {
            var cur = dep;
            while (cur is not null)
            {
                if (cur is TextBox or ButtonBase)
                {
                    return;
                }
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        if (Keyboard.FocusedElement is TextBox tb && tb.DataContext is CartRow row)
        {
            if (decimal.TryParse(tb.Text.Trim(), out var parsed) && parsed >= 1m)
            {
                row.Quantity = Math.Min(9999m, Math.Floor(parsed));
                RefreshCart();
                ScheduleTrial();
            }
        }

        Keyboard.ClearFocus();
        RestoreScanFocus();
    }

    private void OnQtyMinusClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CartRow row }) return;
        CartGrid.SelectedItem = row;
        if (row.Quantity > 1m)
        {
            row.Quantity -= 1m;
            RefreshCart();
            ScheduleTrial();
        }
    }

    private void OnQtyPlusClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CartRow row }) return;
        CartGrid.SelectedItem = row;
        row.Quantity = Math.Min(9999m, row.Quantity + 1m);
        RefreshCart();
        ScheduleTrial();
    }

    private void OnPosWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 以窗口真实激活态为准，不再依赖非模态后台切换时易滞留的 _isModalOrAdminOpen 锁
        if (!IsActive || _isCheckoutInProgress)
        {
            return;
        }

        // 1. 全局空格收款：兼容中文输入法（Key.ImeProcessed + ImeProcessedKey == Key.Space）
        // 仅在扫码框已有非空搜索词时不抢占，其余任意位置按空格均直接进入收款
        var isSpace = e.Key == Key.Space || (e.Key == Key.ImeProcessed && e.ImeProcessedKey == Key.Space);
        if (isSpace)
        {
            if (ReferenceEquals(Keyboard.FocusedElement, ScanBox) && !string.IsNullOrWhiteSpace(ScanBox.Text))
            {
                return;
            }

            ScanSuggestions.IsOpen = false;
            if (_cart.Count == 0)
            {
                e.Handled = true;
                FeedbackBar.Show(FeedbackLevel.Warning, "购物车为空，请先扫码添加商品。");
                RestoreScanFocus();
                return;
            }

            e.Handled = true;
            OnCheckout(this, new RoutedEventArgs());
            return;
        }

        // 2. 键盘 +/- 快捷增减当前选中行（或最后一行）数量；当扫码框有内容或正在编辑数量框时不抢占
        var isEditingQty = Keyboard.FocusedElement is TextBox tb && !ReferenceEquals(tb, ScanBox);
        var hasScanText = !string.IsNullOrWhiteSpace(ScanBox.Text);
        if (!isEditingQty && !hasScanText && _cart.Count > 0)
        {
            if (e.Key == Key.Add || e.Key == Key.OemPlus)
            {
                var target = CartGrid.SelectedItem as CartRow ?? _cart[^1];
                CartGrid.SelectedItem = target;
                AdjustQuantity(target, 1m);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
            {
                var target = CartGrid.SelectedItem as CartRow ?? _cart[^1];
                CartGrid.SelectedItem = target;
                AdjustQuantity(target, -1m);
                e.Handled = true;
                return;
            }

            if (!ScanSuggestions.IsOpen && e.Key == Key.Down)
            {
                MoveActiveRow(1);
                e.Handled = true;
                return;
            }

            if (!ScanSuggestions.IsOpen && e.Key == Key.Up)
            {
                MoveActiveRow(-1);
                e.Handled = true;
                return;
            }
        }
    }

    private void OnNavAdmin(object sender, RoutedEventArgs e)
    {
        if (_onOpenAdminWorkbench is null)
        {
            MessageBox.Show("后台管理入口尚未配置。", "收银台", MessageBoxButton.OK, MessageBoxImage.Information);
            RestoreScanFocus();
            return;
        }

        _isModalOrAdminOpen = true;
        _onOpenAdminWorkbench();
    }

    /// <summary>
    /// 后台管理工作台关闭并返回收银台时调用：保护购物车并刷新商品最新价格/库存，恢复扫码焦点。
    /// </summary>
    public async Task OnReturnedFromAdminAsync()
    {
        _isModalOrAdminOpen = false;
        await RefreshGoodsAsync();

        if (_cart.Count > 0)
        {
            var latestMap = _goodsList.ToDictionary(
                x => x.Id,
                x => (x.SalePrice, x.Stock, true));
            var report = PosShortcutPolicy.ReconcileCartWithCatalog(_cart, latestMap);
            RefreshCart();
            ScheduleTrial();

            if (report.HasAnyChange)
            {
                var parts = new List<string>();
                if (report.PriceChangedCount > 0) parts.Add($"{report.PriceChangedCount} 项价格已更新");
                if (report.StockChangedCount > 0) parts.Add($"{report.StockChangedCount} 项库存已刷新");
                if (report.OffShelfGoodsNames.Count > 0) parts.Add($"已下架：{string.Join("、", report.OffShelfGoodsNames)}");
                StockNoticeText.Text = $"后台数据变更已同步：{string.Join("；", parts)}，请核对后再结算。";
                StockNoticeBar.Visibility = Visibility.Visible;
            }
        }

        Activate();
        RestoreScanFocus();
    }

    private void OnSwitchCashier(object sender, RoutedEventArgs e)
    {
        if (_cart.Count > 0)
        {
            if (!Controls.NebulaConfirmDialog.Confirm(
                    this,
                    "切换收银员",
                    "当前购物车还有未结算商品，切换收银员将返回登录页，确定继续吗？",
                    confirmText: "确认切换",
                    isDanger: true))
            {
                RestoreScanFocus();
                return;
            }
        }

        _onSwitchCashier?.Invoke();
    }

    public void RestoreScanFocus()
    {
        var focused = Keyboard.FocusedElement;
        var isEditingQuantity = focused is TextBox tb && !ReferenceEquals(tb, ScanBox);
        if (PosShortcutPolicy.ShouldRestoreScanFocus(IsActive, _isModalOrAdminOpen, isEditingQuantity))
        {
            ScanBox.Focus();
        }
    }

    private void OnNavPlaceholder(object sender, RoutedEventArgs e)
    {
        var btn = sender as Button;
        var name = btn?.Tag?.ToString() ?? btn?.Content?.ToString() ?? "该功能";
        MessageBox.Show($"「{name}」入口将在后续阶段接入。", "收银台", MessageBoxButton.OK, MessageBoxImage.Information);
        RestoreScanFocus();
    }

    private void OnDismissStockNotice(object sender, RoutedEventArgs e)
    {
        _stockNoticeDismissed = true;
        StockNoticeBar.Visibility = Visibility.Collapsed;
        ScanBox.Focus();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _scanner.Stop();
        _clockTimer.Stop();
        _trialTimer.Stop();
        _suggestionTimer.Stop();
    }

}
