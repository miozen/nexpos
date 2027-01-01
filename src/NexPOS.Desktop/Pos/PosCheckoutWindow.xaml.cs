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
                picked.Balance, picked.Coupon, picked.VoucherCount)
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

    // ---------- 购物车与库存 ----------

    private void RefreshCart()
    {
        for (var i = 0; i < _cart.Count; i++)
        {
            _cart[i].RowIndex = i + 1;
        }

        _stockNoticeDismissed = false;
        ShowStockNotice();
        // 仅在购物车清空时切回待机轮播，避免购物过程中修改数量导致客显闪烁跳回轮播
        if (_cart.Count == 0)
        {
            _displayState.ShowStandby();
        }
    }

    private void ShowStockNotice()
    {
        var insufficient = _cart.Where(x => x.Quantity > x.Stock).ToList();
        if (_stockNoticeDismissed || insufficient.Count == 0)
        {
            StockNoticeBar.Visibility = Visibility.Collapsed;
            return;
        }

        StockNoticeText.Text = string.Join("；", insufficient.Select(x =>
            x.Stock <= 0
                ? $"{x.GoodsName}：库存为 0，已选 {x.Quantity:N0}"
                : $"{x.GoodsName}：库存不足，现有 {x.Stock:N0}，已选 {x.Quantity:N0}"));
        StockNoticeBar.Visibility = Visibility.Visible;
    }

    private void AddToCart(GoodsListItem item)
    {
        var existing = _cart.FirstOrDefault(x => x.GoodsId == item.Id);
        if (existing is not null)
        {
            existing.Quantity += 1m;
        }
        else
        {
            _cart.Add(new CartRow
            {
                GoodsId = item.Id,
                GoodsName = item.Name,
                Barcode = item.Barcode,
                BrandId = item.BrandId,
                CategoryId = item.CategoryId,
                CategoryName = item.CategoryName,
                Quantity = 1m,
                SalePrice = item.SalePrice,
                MemberPrice = item.SalePrice,
                CouponAmount = 0m,
                Stock = item.Stock,
                IsCombo = item.IsCombo,
                IsDiscountParticipable = item.IsDiscountParticipable
            });
        }

        CartGrid.SelectedIndex = _cart.Count - 1;
        RefreshCart();
        ScheduleTrial();
        ScanBox.Clear();
        ScanBox.Focus();
    }

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not CartRow row)
        {
            return;
        }

        _cart.Remove(row);
        RefreshCart();
        ScheduleTrial();
        ScanBox.Focus();
    }

    private void OnQtyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row || !box.IsKeyboardFocusWithin)
        {
            return;
        }

        if (decimal.TryParse(box.Text.Trim(), out var parsed) && parsed >= 1m)
        {
            var clamped = Math.Min(9999m, Math.Floor(parsed));
            if (row.Quantity != clamped)
            {
                row.Quantity = clamped;
                ShowStockNotice();
                ScheduleTrial();
            }
        }
    }

    private void OnQtyLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row)
        {
            return;
        }

        if (!decimal.TryParse(box.Text.Trim(), out var qty) || qty < 1m)
        {
            qty = 1m;
        }

        qty = Math.Min(9999m, Math.Floor(qty));
        row.Quantity = qty;
        box.Text = qty.ToString("0");
        RefreshCart();
        ScheduleTrial();
    }

    private void OnQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            ScanBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Add || e.Key == Key.OemPlus)
        {
            AdjustQuantity(row, 1m);
            e.Handled = true;
        }
        else if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
        {
            AdjustQuantity(row, -1m);
            e.Handled = true;
        }
    }

    private void AdjustQuantity(CartRow row, decimal delta)
    {
        var next = Math.Clamp(row.Quantity + delta, 1m, 9999m);
        if (next == row.Quantity)
        {
            return;
        }

        row.Quantity = next;
        RefreshCart();
        ScheduleTrial();
    }

    private void MoveActiveRow(int delta)
    {
        if (_cart.Count == 0)
        {
            return;
        }

        var current = CartGrid.SelectedIndex;
        var next = current < 0
            ? (delta > 0 ? 0 : _cart.Count - 1)
            : Math.Clamp(current + delta, 0, _cart.Count - 1);
        CartGrid.SelectedIndex = next;
        CartGrid.ScrollIntoView(_cart[next]);
    }

    private void OnClearCart(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            return;
        }

        if (!NebulaConfirmDialog.Confirm(this, "清空购物车",
                "当前购物车非空，确定要彻底清空当前所有商品吗？",
                confirmText: "确认清空", isDanger: true))
        {
            ScanBox.Focus();
            return;
        }

        _cart.Clear();
        RefreshCart();
        ResetTotals();
        ResetDisplayOrderNo();
        ScanBox.Focus();
    }

    // ---------- 扫码 / 自动补全 ----------

    private void OnScanReceived(string barcode)
    {
        var match = _goodsList.FirstOrDefault(x =>
            string.Equals(x.Barcode, barcode, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            AddToCart(match);
            return;
        }

        ScanBox.Clear();
        _ = PromptQuickCreateProductAsync(barcode);
    }

    private static bool IsBarcodeLike(string keyword)
        => keyword.Length >= 6 && keyword.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private async Task PromptQuickCreateProductAsync(string barcode)
    {
        var clean = (barcode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return;

        var canCreate = _currentUser.HasPermission(Domain.System.PermissionCatalog.GoodsEdit);
        if (!canCreate)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, $"条码「{clean}」尚未建档，请联系管理员新增商品。", autoHide: true);
            RestoreScanFocus();
            return;
        }

        _isModalOrAdminOpen = true;
        try
        {
            if (!NebulaConfirmDialog.Confirm(
                    this,
                    "未建档商品",
                    $"条码「{clean}」尚未录入系统，是否立即快速新建商品？",
                    confirmText: "立即建档"))
            {
                return;
            }

            var catalog = await _goodsService.GetCatalogAsync();
            var editor = new ProductEditorWindow(
                catalog.Brands,
                catalog.Categories,
                null,
                (brandId, productId) => _goodsService.GetPriceMatrixContextAsync(brandId, productId),
                initialBarcode: clean)
            {
                Owner = this
            };

            if (editor.ShowDialog() != true) return;

            var newProductId = await _goodsService.AddProductAsync(editor.Request);
            if (editor.HasStockChanged && _inventoryService is not null)
            {
                await _inventoryService.ManualAdjustAsync(
                    new ManualAdjustRequest(newProductId, editor.TargetStock, "前台快捷建档初始化库存"));
            }

            await RefreshGoodsAsync();
            var created = _goodsList.FirstOrDefault(x => x.Id == newProductId)
                          ?? _goodsList.FirstOrDefault(x => string.Equals(x.Barcode, clean, StringComparison.OrdinalIgnoreCase));
            if (created is not null)
            {
                AddToCart(created);
                FeedbackBar.Show(FeedbackLevel.Success, $"商品「{created.Name}」已建档并加入购物车。", autoHide: true);
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Success, "商品已建档。", autoHide: true);
            }
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message, autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"新建商品失败：{ex.Message}", autoHide: true);
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnEnterEmpty()
    {
        // 旧版 useScanner：空缓冲回车 = 空格收款；输入框有内容时交给输入框自身处理。
        if (string.IsNullOrWhiteSpace(ScanBox.Text) && _cart.Count > 0 && !CheckoutButton.IsFocused)
        {
            OnCheckout(this, new RoutedEventArgs());
        }
    }

    private void OnScanTextChanged(object sender, TextChangedEventArgs e)
        => ScheduleSuggestions();

    private void ScheduleSuggestions()
    {
        _suggestionTimer.Stop();
        _suggestionTimer.Start();
    }

    private void OnSuggestionTimerTick(object? sender, EventArgs e)
    {
        _suggestionTimer.Stop();
        var keyword = ScanBox.Text.Trim();
        var generation = ++_suggestionGeneration;

        if (keyword.Length == 0)
        {
            _suggestions = [];
            SuggestionList.ItemsSource = _suggestions;
            ScanSuggestions.IsOpen = false;
            return;
        }

        var matches = _goodsList
            .Where(x => x.Barcode.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        x.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(x.MnemonicCode) && x.MnemonicCode.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            .Take(20)
            .ToList();
        if (generation != _suggestionGeneration)
        {
            return;
        }

        _suggestions = matches;
        SuggestionList.ItemsSource = _suggestions;
        SuggestionList.SelectedIndex = matches.Count > 0 ? 0 : -1;
        ScanSuggestions.IsOpen = matches.Count > 0;
    }

    private void OnScanKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ScanSuggestions.IsOpen = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && ScanSuggestions.IsOpen && _suggestions.Count > 0)
        {
            SuggestionList.SelectedIndex = Math.Min(SuggestionList.SelectedIndex + 1, _suggestions.Count - 1);
            if (SuggestionList.SelectedItem is not null) SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && ScanSuggestions.IsOpen && _suggestions.Count > 0)
        {
            SuggestionList.SelectedIndex = Math.Max(SuggestionList.SelectedIndex - 1, 0);
            if (SuggestionList.SelectedItem is not null) SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (ScanSuggestions.IsOpen && SuggestionList.SelectedItem is GoodsListItem selected)
            {
                AddToCart(selected);
                ScanSuggestions.IsOpen = false;
                e.Handled = true;
                return;
            }

            var keyword = ScanBox.Text.Trim();
            if (keyword.Length == 0)
            {
                return;
            }

            var matches = _goodsList.Where(x =>
                string.Equals(x.Barcode, keyword, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, keyword, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.MnemonicCode) && x.MnemonicCode.Contains(keyword, StringComparison.OrdinalIgnoreCase))).ToList();
            if (matches.Count == 1)
            {
                AddToCart(matches[0]);
                ScanSuggestions.IsOpen = false;
            }
            else if (matches.Count > 1)
            {
                _suggestions = matches.Take(20).ToList();
                SuggestionList.ItemsSource = _suggestions;
                SuggestionList.SelectedIndex = 0;
                ScanSuggestions.IsOpen = true;
            }
            else if (IsBarcodeLike(keyword))
            {
                ScanBox.Clear();
                ScanSuggestions.IsOpen = false;
                _ = PromptQuickCreateProductAsync(keyword);
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Warning, $"未找到匹配商品：{keyword}", autoHide: true);
            }
            e.Handled = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(ScanBox.Text))
        {
            return;
        }

        if (e.Key == Key.Space)
        {
            var focused = Keyboard.FocusedElement;
            var isOtherInput = (focused is TextBox tb && !ReferenceEquals(tb, ScanBox))
                               || focused is PasswordBox
                               || focused is ComboBox;
            if (!PosShortcutPolicy.CanTriggerSpaceCheckout(
                    IsActive, _isModalOrAdminOpen, _isCheckoutInProgress,
                    ReferenceEquals(focused, ScanBox), isOtherInput, ScanBox.Text))
            {
                return;
            }

            if (_cart.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Info, "购物车为空，请先扫码或搜索商品。", autoHide: true);
            }
            else
            {
                OnCheckout(this, new RoutedEventArgs());
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            MoveActiveRow(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveActiveRow(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Add || e.Key == Key.OemPlus)
        {
            if (CartGrid.SelectedItem is CartRow row)
            {
                AdjustQuantity(row, 1m);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
        {
            if (CartGrid.SelectedItem is CartRow row)
            {
                AdjustQuantity(row, -1m);
            }
            e.Handled = true;
        }
    }

    private void OnSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is GoodsListItem item)
        {
            AddToCart(item);
            ScanSuggestions.IsOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnSuggestionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is GoodsListItem item)
        {
            AddToCart(item);
            ScanSuggestions.IsOpen = false;
            RestoreScanFocus();
        }
    }

    // ---------- 会员 ----------

    private void OnBindMember(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new MemberPickerDialog(_memberService) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedMember is { } member)
            {
                var badges = member.BrandLevelDesc.Select(x => $"{x.Key} {x.Value}").ToList();
                _member = new BoundMember(
                    member.Id, member.Name, member.Phone,
                    badges.Count == 0 ? "普通会员" : string.Join("  ", badges),
                    badges,
                    member.Balance, member.Coupon, member.VoucherCount,
                    new Dictionary<string, string>(member.BrandLevels));
                // L-01: 切换会员前先重置各行为零售价与零券额，防止 UI 残留上一位会员价格
                foreach (var row in _cart)
                {
                    row.MemberPrice = row.SalePrice;
                    row.CouponAmount = 0m;
                }
                UpdateMemberPanel();
                ScheduleTrial();
            }
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "会员绑定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        ScanBox.Focus();
    }

    private void OnClearMember(object sender, RoutedEventArgs e)
    {
        _member = null;
        // 退出绑定会员后立即恢复购物车各行为零售价且清零会员券
        foreach (var row in _cart)
        {
            row.MemberPrice = row.SalePrice;
            row.CouponAmount = 0m;
        }
        UpdateMemberPanel();
        ScheduleTrial();
        ScanBox.Focus();
    }

    private void UpdateMemberPanel()
    {
        if (_member is null)
        {
            MemberPanel.Visibility = Visibility.Visible;
            MemberBoundPanel.Visibility = Visibility.Collapsed;
            return;
        }

        MemberPanel.Visibility = Visibility.Collapsed;
        MemberBoundPanel.Visibility = Visibility.Visible;
        BoundMemberNameText.Text = _member.Name;
        BoundMemberPhoneText.Text = _member.Phone;
        if (_member.LevelBadges.Count > 0)
        {
            BoundMemberLevelItems.ItemsSource = _member.LevelBadges;
            BoundMemberLevelItems.Visibility = Visibility.Visible;
            BoundMemberLevelEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            BoundMemberLevelItems.ItemsSource = null;
            BoundMemberLevelItems.Visibility = Visibility.Collapsed;
            BoundMemberLevelEmptyText.Visibility = Visibility.Visible;
        }
        BoundBalanceText.Text = $"¥{_member.Balance:N2}";
        BoundCouponText.Text = $"¥{_member.Coupon:N2}";
        BoundVoucherText.Text = $"{_member.VoucherCount} 张";
    }

    // ---------- 自动计价（旧版 runTrial，无独立按钮） ----------

    private void ScheduleTrial()
    {
        _trialTimer.Stop();
        _trialTimer.Start();
    }

    private void OnTrialTimerTick(object? sender, EventArgs e)
    {
        _trialTimer.Stop();
        _ = CalculateTrialAsync();
    }

    private TrialRequest BuildTrialRequest() => new(
        _cart.Select(x => new CartLineRequest(
            x.GoodsId, x.GoodsName, x.BrandId, x.Barcode, x.Quantity,
            x.MemberPrice, x.CouponAmount, x.IsDiscountParticipable, x.IsCombo,
            x.CategoryId, x.CategoryName)).ToList(),
        _member?.Id ?? 0L,
        0, null, 0m, false, []);

    private async Task<TrialResult?> CalculateTrialAsync()
    {
        if (_cart.Count == 0)
        {
            ResetTotals();
            return null;
        }

        var generation = ++_trialGeneration;
        try
        {
            var trial = await _cashier.TrialAsync(BuildTrialRequest());
            if (generation != _trialGeneration)
            {
                return null;
            }

            _lastTrial = trial;
            ApplyTrialToUi(trial);
            return trial;
        }
        catch (BusinessException ex)
        {
            if (generation != _trialGeneration)
            {
                return null;
            }
            _lastTrial = null;
            PromoText.Text = ex.Message;
            return null;
        }
    }

    private void ApplyTrialToUi(TrialResult trial)
    {
        // 将服务端按价格矩阵与品牌双轨重算的会员价/会员券写回每一行购物车
        var lineByGoods = trial.Lines.ToDictionary(x => x.GoodsId);
        foreach (var row in _cart)
        {
            if (lineByGoods.TryGetValue(row.GoodsId, out var priced))
            {
                row.MemberPrice = priced.MemberPrice;
                row.CouponAmount = priced.CouponAmount;
            }
        }

        TotalCountText.Text = $"共 {_cart.Sum(x => x.Quantity):0} 件";
        FinalPayText.Text = $"¥{trial.FinalPayAmount:N2}";
        PromoText.Text = trial.ParticipatingAmount > 0m
            ? $"满减总额: ¥{trial.ParticipatingAmount:N2}"
            : string.Empty;

        // 1:1 复刻原版 BottomConsole.vue：此处仅展示本单实际要抵扣的会员券总额（会员券属于会员资产）
        CouponText.Text = $"已省/券扣: ¥{trial.ActualCouponDeduct:N2}";

        // 实时推送结构化商品卡片与脱敏会员名至客显副屏状态机
        _displayState.MaskedMemberName = PosDisplayState.MaskMemberName(_member?.Name);
        _displayState.CartLines = trial.Lines.Select(x =>
            new DisplayCartLineItem(x.GoodsName, x.Quantity, x.RetailPrice, x.MemberPrice, x.SubTotal)).ToList();
        var mirror = string.Join("\n", trial.Lines.Select(x => $"{x.GoodsName} ×{x.Quantity:N0}  ¥{x.SubTotal:N2}"));
        _displayState.ShowCashier(mirror, string.Empty, string.Empty, trial.FinalPayAmount);
    }

    private void ResetTotals()
    {
        TotalCountText.Text = "共 0 件";
        FinalPayText.Text = "¥0.00";
        PromoText.Text = string.Empty;
        CouponText.Text = "已省/券扣: ¥0.00";
        _lastTrial = null;
        _displayState.CartLines = [];
        _displayState.MaskedMemberName = string.Empty;
    }

    // ---------- 收款 ----------

    private async void OnCheckout(object sender, RoutedEventArgs e)
    {
        if (_isCheckoutInProgress)
        {
            return;
        }

        if (_cart.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "购物车为空，请先扫码添加商品。");
            RestoreScanFocus();
            return;
        }

        // 库存不足硬守卫（提示行内一键补货）
        var lowStockRow = _cart.FirstOrDefault(x => x.IsLowStock);
        if (lowStockRow is not null)
        {
            StockNoticeText.Text = $"结算中断！商品【{lowStockRow.GoodsName}】库存不足，当前仅剩 {lowStockRow.Stock:0.###} 件，请点击行内「补货」或调减数量。";
            StockNoticeBar.Visibility = Visibility.Visible;
            FeedbackBar.Show(FeedbackLevel.Warning, $"商品【{lowStockRow.GoodsName}】库存不足，请先补货。");
            RestoreScanFocus();
            return;
        }

        _isCheckoutInProgress = true;
        CheckoutButton.IsEnabled = false;
        try
        {
            if (Keyboard.FocusedElement is TextBox activeBox && activeBox.DataContext is CartRow activeRow)
            {
                if (decimal.TryParse(activeBox.Text.Trim(), out var parsedQty) && parsedQty >= 1m)
                {
                    activeRow.Quantity = Math.Min(9999m, Math.Floor(parsedQty));
                }
            }

            _trialTimer.Stop();
            var trial = await CalculateTrialAsync();
            if (trial is null)
            {
                return;
            }

            // 加载会员可用满减券与动态支付子标签字典
            IReadOnlyList<MemberAvailableCouponDto> availCoupons = [];
            if (_member is not null && _marketingService is not null)
            {
                try { availCoupons = await _marketingService.GetMemberAvailableCouponsAsync(_member.Id); } catch { }
            }

            IReadOnlyList<(string Code, string Name)> payTags = [];
            if (_dictService is not null)
            {
                try
                {
                    payTags = await _dictService.GetActiveOrderedAsync(SystemDictService.DictPaySubTag);
                }
                catch { }
            }

            IReadOnlyList<CheckoutTargetPlanOptionDto> targetPlans = [];
            if (_member is not null && _assetService is not null)
            {
                var cartBrandIds = trial.Lines
                    .Select(l => l.BrandId)
                    .Concat(_cart.Select(c => c.BrandId))
                    .Where(id => id.HasValue && id.Value > 0)
                    .Select(id => id!.Value)
                    .Distinct()
                    .ToList();
                if (cartBrandIds.Count > 0)
                {
                    try { targetPlans = await _assetService.ListCheckoutTargetPlanOptionsAsync(_member.Id, cartBrandIds); } catch { }
                }
            }

            var cartBrandLines = trial.Lines
                .Select(l => new CheckoutCartBrandLine(
                    l.BrandId ?? _cart.FirstOrDefault(c => c.GoodsId == l.GoodsId)?.BrandId,
                    l.SubTotal,
                    PosMath.RoundHalfUp(l.CouponAmount * l.Quantity)))
                .ToList();

            var ctx = new CheckoutDialogContext(
                BaseFinalPay: trial.FinalPayAmount,
                CouponDeduct: trial.ActualCouponDeduct,
                ParticipatingAmount: trial.ParticipatingAmount,
                TotalQuantity: _cart.Sum(x => x.Quantity),
                MemberId: _member?.Id ?? 0L,
                MemberName: _member?.Name,
                MemberPhone: _member?.Phone,
                MemberBalance: _member?.Balance ?? 0m,
                MemberCoupon: _member?.Coupon ?? 0m,
                MemberVoucherCount: _member?.VoucherCount ?? 0,
                AvailableCoupons: availCoupons,
                PaySubTags: payTags,
                TargetPlanOptions: targetPlans,
                CartBrandLines: cartBrandLines);

            // 打开混合收银工作站时，客显副屏进入「请支付」扫码态
            _displayState.PaymentPromptText = "请支付";
            _displayState.PaymentPromptAmount = trial.FinalPayAmount;

            _isModalOrAdminOpen = true;
            CheckoutDialogResult? dialogResult;
            try
            {
                var dialog = new CheckoutDialog(ctx) { Owner = this };
                if (dialog.ShowDialog() != true || dialog.Result is null)
                {
                    _displayState.PaymentPromptText = string.Empty;
                    return;
                }

                dialogResult = dialog.Result;
            }
            finally
            {
                _isModalOrAdminOpen = false;
            }

            await CheckoutAsync(dialogResult);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"收款过程发生异常：{ex.Message}");
        }
        finally
        {
            _isCheckoutInProgress = false;
            CheckoutButton.IsEnabled = true;
            RestoreScanFocus();
        }
    }

    private async Task CheckoutAsync(CheckoutDialogResult dialogResult)
    {
        try
        {
            var trialRequest = BuildTrialRequest() with
            {
                Payments = dialogResult.Payments,
                ManualDeduct = dialogResult.ManualDeduct,
                WaiveCoupon = dialogResult.WaiveCoupon,
                VoucherCount = dialogResult.VoucherCount,
                VoucherRule = dialogResult.VoucherRule
            };
            var requestNo = "REQ" + DateTime.Now.ToString("yyyyMMddHHmmss")
                + Random.Shared.Next(0, 10000).ToString("D4");
            var result = await _cashier.CheckoutAsync(new CheckoutRequest(
                requestNo, trialRequest, null, _member?.Name ?? "零售",
                SelectedTargetPlanIds: dialogResult.SelectedTargetPlanIds));

            _cart.Clear();
            // 结算成功后自动退出已绑定会员，左下角恢复显示「上一单结算快照」
            _member = null;
            UpdateMemberPanel();
            RefreshCart();
            ResetTotals();
            ResetDisplayOrderNo();

            LastTotalText.Text = $"¥{result.Pricing.FinalPayAmount:N2}";
            LastPaidText.Text = $"¥{result.Pricing.TotalPaid:N2}";
            LastCouponText.Text = $"¥{result.Pricing.ActualCouponDeduct:N2}";

            _displayState.ShowPaySuccess(result.Pricing.FinalPayAmount);
            var changeHint = result.Pricing.ChangeAmount > 0m ? $"，找零 ¥{result.Pricing.ChangeAmount:N2}" : string.Empty;
            FeedbackBar.Show(FeedbackLevel.Success, $"结算成功（{result.OrderNo}），实收 ¥{result.Pricing.FinalPayAmount:N2}{changeHint}。");

            if (!result.Replayed)
            {
                var hasCash = dialogResult.Payments.Any(p =>
                    string.Equals(p.PayMethodCode, PaymentMethod.Cash, StringComparison.OrdinalIgnoreCase));
                _ = _receiptPrint.PrintAfterCheckoutAsync(result.OrderNo, hasCash);
            }

            await RefreshGoodsAsync();
            _ = RestoreStandbyAfterDelayAsync();
            ScanBox.Focus();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"结算失败：{ex.Message}");
            ScanBox.Focus();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"结算发生系统异常：{ex.Message}");
            ScanBox.Focus();
        }
    }

    private CancellationTokenSource? _standbyCts;

    private async Task RestoreStandbyAfterDelayAsync()
    {
        _standbyCts?.Cancel();
        _standbyCts?.Dispose();
        var cts = new CancellationTokenSource();
        _standbyCts = cts;
        try
        {
            await Task.Delay(3000, cts.Token);
            // STAB-23: 仅当 3 秒内未开始下一笔新交易（购物车为空）时才恢复待机
            if (!cts.IsCancellationRequested && _cart.Count == 0)
            {
                _displayState.ShowStandby();
            }
        }
        catch (TaskCanceledException) { }
    }

    // ---------- 挂单 / 钱箱 ----------

    private void OnSuspend(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            if (_suspendedStore.LoadAll().Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Info, "当前没有挂单记录。", autoHide: true);
            }
            else
            {
                OpenRetrieveDialog();
            }
            ScanBox.Focus();
            return;
        }

        try
        {
            _suspendedStore.Add(new SuspendedCartSnapshot
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                MemberId = _member?.Id ?? 0L,
                MemberName = _member?.Name ?? string.Empty,
                MemberPhone = _member?.Phone ?? string.Empty,
                MemberLevelDesc = _member?.LevelDesc ?? string.Empty,
                MemberBalance = _member?.Balance ?? 0m,
                MemberCoupon = _member?.Coupon ?? 0m,
                MemberVoucherCount = _member?.VoucherCount ?? 0,
                Total = _lastTrial?.FinalPayAmount ?? 0m,
                Cart = [.. _cart]
            });
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"挂单保存失败（请检查数据目录权限或磁盘空间）：{ex.Message}");
            ScanBox.Focus();
            return;
        }

        _cart.Clear();
        RefreshCart();
        ResetTotals();
        ResetDisplayOrderNo();
        UpdateSuspendCount();
        FeedbackBar.Show(NexPOS.Desktop.Controls.FeedbackLevel.Success, "订单已挂起，可随时点击「挂单」取回。", autoHide: true);
        ScanBox.Focus();
    }

    private void OpenRetrieveDialog()
    {
        var suspended = _suspendedStore.LoadAll();
        if (suspended.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Info, "没有挂单记录。", autoHide: true);
            return;
        }

        var dialog = new RetrieveSuspendedDialog(suspended) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedIndex < 0 ||
            dialog.SelectedIndex >= suspended.Count)
        {
            return;
        }

        // 按 Id 精确取回，避免持久化列表顺序变化导致取错单。
        var selected = suspended[dialog.SelectedIndex];
        SuspendedCartSnapshot? snapshot;
        try
        {
            snapshot = _suspendedStore.Take(selected.Id);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"取回挂单写盘失败：{ex.Message}");
            return;
        }
        if (snapshot is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该挂单已被取走，请重新选择。", autoHide: true);
            return;
        }

        _cart.Clear();
        foreach (var item in snapshot.Cart)
        {
            _cart.Add(item);
        }
        _member = snapshot.MemberId > 0
            ? new BoundMember(
                snapshot.MemberId, snapshot.MemberName, snapshot.MemberPhone,
                snapshot.MemberLevelDesc,
                string.IsNullOrWhiteSpace(snapshot.MemberLevelDesc) || snapshot.MemberLevelDesc is "普通会员" or "普通客"
                    ? []
                    : snapshot.MemberLevelDesc.Split(["  ", "、"], StringSplitOptions.RemoveEmptyEntries),
                snapshot.MemberBalance, snapshot.MemberCoupon,
                snapshot.MemberVoucherCount, [])
            : null;
        UpdateMemberPanel();
        RefreshCart();
        UpdateSuspendCount();
        ScheduleTrial();
    }

    private void UpdateSuspendCount()
    {
        var count = _suspendedStore.LoadAll().Count;
        SuspendCountText.Text = count > 0 ? count.ToString() : string.Empty;
    }

    private async void OnOpenDrawer(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var sent = await _receiptPrint.OpenCashDrawerAsync();
            FeedbackBar.Show(
                sent ? FeedbackLevel.Success : FeedbackLevel.Warning,
                sent ? "钱箱开启指令已发送。" : "未检测到默认打印机或发送失败，钱箱指令已跳过。",
                autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"开钱箱失败：{ex.Message}");
        }
        finally
        {
            if (sender is Button btn2) btn2.IsEnabled = true;
            ScanBox.Focus();
        }
    }

    private void ResetDisplayOrderNo()
    {
        _displayOrderNo = "POS" + DateTime.Now.ToString("yyyyMMddHHmmss")
            + Random.Shared.Next(0, 10000).ToString("D4");
        OrderNoText.Text = $"流水号: {_displayOrderNo}";
    }
}
