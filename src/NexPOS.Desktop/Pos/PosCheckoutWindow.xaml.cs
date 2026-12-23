using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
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
        bool IsCombo, bool IsDiscountParticipable)
    {
        public string DisplayName => $"{Name}  ({Barcode})  ¥{SalePrice:N2}  存: {Stock:N0}";
    }

    private sealed record BoundMember(
        long Id, string Name, string Phone, string LevelDesc,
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
        Action? onSwitchCashier = null)
    {
        InitializeComponent();

        _cashier = cashier;
        _goodsService = goodsService;
        _memberService = memberService;
        _displayState = displayState;
        _suspendedStore = suspendedStore;
        _receiptPrint = receiptPrint;
        _orderQueryService = orderQueryService;
        _orderRefundService = orderRefundService;
        _currentUser = currentUser;
        _onOpenAdminWorkbench = onOpenAdminWorkbench;
        _onSwitchCashier = onSwitchCashier;

        _scanner = new ScannerInputCoordinator();
        _scanner.ScanReceived += OnScanReceived;
        _scanner.EnterWithEmptyBuffer += OnEnterEmpty;
        PreviewKeyDown += _scanner.OnPreviewKeyDown;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += OnClockTick;
        _trialTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _trialTimer.Tick += OnTrialTimerTick;
        _suggestionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _suggestionTimer.Tick += OnSuggestionTimerTick;

        CartGrid.ItemsSource = _cart;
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
                    x.SalePrice, x.Stock, x.IsCombo, x.IsDiscountParticipable))
                .ToList();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "收银台", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            new OrderManagementWindow(_orderQueryService, _orderRefundService, _receiptPrint)
            {
                Owner = this
            }.ShowDialog();
            _displayState.ShowStandby();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "销售单", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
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
            var confirm = MessageBox.Show(
                "当前购物车还有未结算商品，切换收银员将返回登录页，确定继续吗？",
                "切换收银员",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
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
        _displayState.ShowStandby();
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

        if (MessageBox.Show("⚠ 购物车非空，确定要彻底清空当前所有商品吗？", "高危操作警告",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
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

        MessageBox.Show($"条码 [{barcode}] 未录入系统，请先到商品资料建档。", "未建档商品",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        ScanBox.Clear();
        ScanBox.Focus();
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
                        x.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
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
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && ScanSuggestions.IsOpen && _suggestions.Count > 0)
        {
            SuggestionList.SelectedIndex = Math.Max(SuggestionList.SelectedIndex - 1, 0);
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
                string.Equals(x.Name, keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
            {
                AddToCart(matches[0]);
                ScanSuggestions.IsOpen = false;
            }
            else if (matches.Count > 1)
            {
                ScanSuggestions.IsOpen = true;
            }
            else
            {
                MessageBox.Show($"[{keyword}] 未找到匹配商品。", "扫码", MessageBoxButton.OK, MessageBoxImage.Information);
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
                MessageBox.Show("购物车是空的，请先扫码商品。", "收银台", MessageBoxButton.OK, MessageBoxImage.Information);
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

    private void OnSuggestionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is GoodsListItem item)
        {
            AddToCart(item);
            ScanSuggestions.IsOpen = false;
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
                _member = new BoundMember(
                    member.Id, member.Name, member.Phone,
                    member.BrandLevelDesc.Count == 0
                        ? "普通客"
                        : string.Join("、", member.BrandLevelDesc.Select(x => $"{x.Key}:{x.Value}")),
                    member.Balance, member.Coupon, member.VoucherCount,
                    new Dictionary<string, string>(member.BrandLevels));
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
        BoundMemberLevelText.Text = _member.LevelDesc;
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
        TotalCountText.Text = $"共 {_cart.Sum(x => x.Quantity):0} 件";
        FinalPayText.Text = $"¥{trial.FinalPayAmount:N2}";
        PromoText.Text = trial.ParticipatingAmount > 0m
            ? $"满减总额: ¥{trial.ParticipatingAmount:N2}"
            : string.Empty;

        var saved = trial.ActualCouponDeduct + trial.ManualDeduct;
        CouponText.Text = $"已省/券扣: ¥{saved:N2}";

        var mirror = string.Join("\n", trial.Lines.Select(x => $"{x.GoodsName} ×{x.Quantity:N0}  ¥{x.SubTotal:N2}"));
        _displayState.ShowCashier(mirror, string.Empty, "应收金额", trial.FinalPayAmount);
    }

    private void ResetTotals()
    {
        TotalCountText.Text = "共 0 件";
        FinalPayText.Text = "¥0.00";
        PromoText.Text = string.Empty;
        CouponText.Text = "已省/券扣: ¥0.00";
        _lastTrial = null;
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
            MessageBox.Show("购物车为空，无法结算。", "收银台", MessageBoxButton.OK, MessageBoxImage.Information);
            RestoreScanFocus();
            return;
        }

        _isCheckoutInProgress = true;
        CheckoutButton.IsEnabled = false;
        try
        {
            // 若焦点仍在数量输入框内，先强制提交当前编辑的数量再试算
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

            _isModalOrAdminOpen = true;
            CheckoutDialogResult? dialogResult;
            try
            {
                var dialog = new CheckoutDialog(trial.FinalPayAmount, _member?.Id ?? 0L) { Owner = this };
                if (dialog.ShowDialog() != true || dialog.Result is null)
                {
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
            FeedbackBar.Show(NexPOS.Desktop.Controls.FeedbackLevel.Error, $"收款过程发生异常：{ex.Message}");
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
                ManualDeduct = dialogResult.ManualDeduct
            };
            var requestNo = "REQ" + DateTime.Now.ToString("yyyyMMddHHmmss")
                + Random.Shared.Next(0, 10000).ToString("D4");
            var result = await _cashier.CheckoutAsync(new CheckoutRequest(
                requestNo, trialRequest, null, _member?.Name ?? "零售"));

            _cart.Clear();
            RefreshCart();
            ResetTotals();
            ResetDisplayOrderNo();

            LastTotalText.Text = $"¥{result.Pricing.FinalPayAmount:N2}";
            LastPaidText.Text = $"¥{result.Pricing.TotalPaid:N2}";
            LastCouponText.Text = $"¥{result.Pricing.ActualCouponDeduct:N2}";

            _displayState.ShowPaySuccess(result.Pricing.FinalPayAmount);
            MessageBox.Show(
                $"结算成功！\n订单号：{result.OrderNo}\n应收：¥{result.Pricing.FinalPayAmount:N2}\n找零：¥{result.Pricing.ChangeAmount:N2}",
                "结算成功", MessageBoxButton.OK, MessageBoxImage.Information);

            // 真机外设验收延后：打印失败降级为日志，不阻断结算。幂等回放不重复打印。
            if (!result.Replayed)
            {
                var hasCash = dialogResult.Payments.Any(p =>
                    string.Equals(p.PayMethodCode, PaymentMethod.Cash, StringComparison.OrdinalIgnoreCase));
                _ = _receiptPrint.PrintAfterCheckoutAsync(result.OrderNo, hasCash);
            }

            _ = RestoreStandbyAfterDelayAsync();
            ScanBox.Focus();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "结算失败", MessageBoxButton.OK, MessageBoxImage.Error);
            ScanBox.Focus();
        }
    }

    private async Task RestoreStandbyAfterDelayAsync()
    {
        await Task.Delay(3000);
        _displayState.ShowStandby();
    }

    // ---------- 挂单 / 钱箱 ----------

    private void OnSuspend(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            if (_suspendedStore.LoadAll().Count == 0)
            {
                MessageBox.Show("当前没有挂单记录。", "挂单", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                OpenRetrieveDialog();
            }
            ScanBox.Focus();
            return;
        }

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
            MessageBox.Show("没有挂单记录。", "取回挂单", MessageBoxButton.OK, MessageBoxImage.Information);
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
        var snapshot = _suspendedStore.Take(selected.Id);
        if (snapshot is null)
        {
            MessageBox.Show("该挂单已被取走，请重新选择。", "取回挂单", MessageBoxButton.OK, MessageBoxImage.Information);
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
                snapshot.MemberLevelDesc, snapshot.MemberBalance, snapshot.MemberCoupon,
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

    private void OnOpenDrawer(object sender, RoutedEventArgs e)
    {
        var sent = _receiptPrint.OpenCashDrawer();
        MessageBox.Show(
            sent ? "钱箱开启指令已发送。" : "未检测到默认打印机或发送失败，钱箱指令已跳过。",
            "钱箱", MessageBoxButton.OK,
            sent ? MessageBoxImage.Information : MessageBoxImage.Warning);
        ScanBox.Focus();
    }

    private void ResetDisplayOrderNo()
    {
        _displayOrderNo = "POS" + DateTime.Now.ToString("yyyyMMddHHmmss")
            + Random.Shared.Next(0, 10000).ToString("D4");
        OrderNoText.Text = $"流水号: {_displayOrderNo}";
    }
}
