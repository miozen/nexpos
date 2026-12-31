using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 前后台统一会员权益工作区（1:1 对齐 V1.0.14 MemberBenefitWorkspace + Quantity/Amount/Target Panel）：
/// - 顶部独立智能选会员（不干扰 POS 销售会员）→ 三卡片首页；
/// - 商品寄存：独立多品清单 + 统一计价试算 + 整单优惠 + 组合支付 + 生成正式订单（不扣库存）+ 一单多品提货预览与原子出库；
/// - 品牌权益包：组合支付购包与凭证 + 选包 + 同品牌多品提货预览与补差组合支付；
/// - 会员升级计划：3 字段建计划（目标档位+初始进度+原因）+ 仅进行中计划可点「取消计划」（必填原因 + 有流水守卫）；
/// - 三类专板底部均嵌入通用办理流水（10/20 条 + 点击关联单据直查详情）；
/// - 支持 useCashierSession 区分前台收银员会话与后台独立管理员会话。
/// </summary>
public partial class MemberBenefitPage : UserControl, IAdminPage
{
    private enum WorkspaceTab { Home, Quantity, Amount, Target }

    private readonly MemberAssetBenefitService _assetService;
    private readonly MemberManagementService _memberService;
    private readonly GoodsManagementService _goodsService;
    private readonly OrderQueryService? _orderQueryService;
    private readonly PosCashierService? _cashierService;
    private readonly SystemDictService? _dictService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;
    private readonly bool _useCashierSession;
    private readonly DispatcherTimer _searchTimer;

    private readonly ObservableCollection<DepositItemRow> _depositItems = [];
    private readonly ObservableCollection<AmtDraftItemRow> _amtDraftItems = [];
    private List<GoodsOption> _catalogGoods = [];
    private List<QtyRightRow> _qtyRightRows = [];
    private List<(string Code, string Name)> _paySubTags = [];

    private MemberView? _selectedMember;
    private MemberBenefitWorkspaceOverviewDto? _currentOverview;
    private TrialResult? _depositTrial;
    private WorkspaceTab _activeTab = WorkspaceTab.Home;
    private int _searchGeneration;
    private bool _isSubmitting;

    public MemberBenefitPage(
        MemberAssetBenefitService assetService,
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore,
        OrderQueryService? orderQueryService = null,
        bool useCashierSession = false,
        PosCashierService? cashierService = null,
        SystemDictService? dictService = null)
    {
        InitializeComponent();
        _assetService = assetService;
        _memberService = memberService;
        _goodsService = goodsService;
        _orderQueryService = orderQueryService;
        _cashierService = cashierService;
        _dictService = dictService;
        _session = session;
        _stateStore = stateStore;
        _useCashierSession = useCashierSession;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += OnSearchTimerTick;

        QtyDepositGrid.ItemsSource = _depositItems;
        AmtPickupDraftGrid.ItemsSource = _amtDraftItems;

        QuantityHistoryControl.Configure(_assetService, _orderQueryService, _session, _useCashierSession);
        AmountHistoryControl.Configure(_assetService, _orderQueryService, _session, _useCashierSession);
        TargetHistoryControl.Configure(_assetService, _orderQueryService, _session, _useCashierSession);

        QuantityHistoryControl.ErrorOccurred += msg => FeedbackBar.Show(FeedbackLevel.Error, msg);
        AmountHistoryControl.ErrorOccurred += msg => FeedbackBar.Show(FeedbackLevel.Error, msg);
        TargetHistoryControl.ErrorOccurred += msg => FeedbackBar.Show(FeedbackLevel.Error, msg);

        Loaded += async (_, _) =>
        {
            ApplyEditPermissions();
            UpdateWorkspaceVisibility();
            await LoadSharedLookupsAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberBenefits;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() => _searchTimer.Stop();

    private IDisposable? BeginScope() => _useCashierSession ? null : _session.BeginAdminScope();

    private bool CanEdit => _useCashierSession
        ? (_session.HasPermission(PermissionCatalog.PosCashier) ||
           _session.HasPermission(PermissionCatalog.MemberEdit) ||
           _session.HasPermission(PermissionCatalog.MemberAdd))
        : (_session.HasAdminPermission(PermissionCatalog.MemberEdit) ||
           _session.HasAdminPermission(PermissionCatalog.MemberAdd));

    private void ApplyEditPermissions()
    {
        var editable = CanEdit;
        AddAmountButton.IsEnabled = editable;
        AddTargetButton.IsEnabled = editable;
        UpdateDepositButtonState();
        UpdatePreviewQtyPickupButtonState();
    }

    private async Task LoadSharedLookupsAsync()
    {
        try
        {
            using (BeginScope())
            {
                var cat = await _goodsService.GetCatalogAsync();
                _catalogGoods = cat.Products
                    .Where(p => string.Equals(p.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(p.Status))
                    .Select(p => new GoodsOption(
                        p.Id, p.BrandId, p.CategoryId, p.CategoryName, p.Name, p.Barcode,
                        (string.IsNullOrWhiteSpace(p.MnemonicCode) ? ChinesePinyinHelper.GetInitials(p.Name) : p.MnemonicCode) ?? string.Empty,
                        p.SalePrice, p.Stock, p.IsCombo, p.IsDiscountParticipable))
                    .ToList();

                if (_dictService is not null)
                {
                    _paySubTags = (await _dictService.GetActiveOrderedAsync(SystemDictService.DictPaySubTag)).ToList();
                }
            }
        }
        catch { }
    }

    // ---------- 顶部独立会员搜索（不干扰 POS 销售会员） ----------

    private void OnMemberSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(MemberSearchBox.Text);
        MemberSearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        MemberSearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(MemberSearchBox.Text))
        {
            MemberSearchPopup.IsOpen = false;
            return;
        }
        _searchTimer.Start();
    }

    private void OnClearMemberSearchClick(object sender, RoutedEventArgs e)
    {
        MemberSearchBox.Clear();
        MemberSearchPopup.IsOpen = false;
        MemberSearchBox.Focus();
    }

    private async void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        var kw = MemberSearchBox.Text.Trim();
        if (!MemberQuickSearchPolicy.ShouldSearch(kw))
        {
            MemberSearchPopup.IsOpen = false;
            return;
        }

        var gen = ++_searchGeneration;
        try
        {
            List<MemberView> hits;
            using (BeginScope())
            {
                hits = await _memberService.SearchMembersAsync(kw);
            }

            if (gen != _searchGeneration) return;
            MemberSuggestList.ItemsSource = hits;
            MemberSuggestList.SelectedIndex = hits.Count > 0 ? 0 : -1;
            MemberSearchPopup.IsOpen = hits.Count > 0;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"搜索会员失败：{ex.Message}");
        }
    }

    private void OnMemberSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { MemberSearchPopup.IsOpen = false; e.Handled = true; return; }
        if (!MemberSearchPopup.IsOpen || MemberSuggestList.Items.Count == 0) return;

        if (e.Key == Key.Down)
        {
            MemberSuggestList.SelectedIndex = Math.Min(MemberSuggestList.SelectedIndex + 1, MemberSuggestList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MemberSuggestList.SelectedIndex = Math.Max(MemberSuggestList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var picked = MemberSuggestList.SelectedItem as MemberView ?? MemberSuggestList.Items[0] as MemberView;
            if (picked is not null) SelectMember(picked);
            e.Handled = true;
        }
    }

    private void OnSuggestListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && MemberSuggestList.SelectedItem is MemberView picked)
        {
            SelectMember(picked);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            MemberSearchPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void OnSuggestItemClick(object sender, MouseButtonEventArgs e)
    {
        if (MemberSuggestList.SelectedItem is MemberView picked) SelectMember(picked);
    }

    private void SelectMember(MemberView member)
    {
        _selectedMember = member;
        _activeTab = WorkspaceTab.Home;
        _depositItems.Clear();
        _depositTrial = null;
        QtyDepositCard.Visibility = Visibility.Collapsed;
        QtyDepositSummaryText.Text = string.Empty;
        _amtDraftItems.Clear();
        MemberSearchPopup.IsOpen = false;
        MemberSearchBox.Clear();
        UpdateMemberHeader();
        UpdateWorkspaceVisibility();
        UpdateDepositButtonState();
        _ = LoadWorkspaceAsync();
    }

    private void OnClearMemberClick(object sender, RoutedEventArgs e)
    {
        _selectedMember = null;
        _currentOverview = null;
        _activeTab = WorkspaceTab.Home;
        _depositItems.Clear();
        _depositTrial = null;
        QtyDepositCard.Visibility = Visibility.Collapsed;
        QtyDepositSummaryText.Text = string.Empty;
        _amtDraftItems.Clear();
        MemberSearchPopup.IsOpen = false;
        MemberSearchBox.Clear();
        UpdateMemberHeader();
        UpdateWorkspaceVisibility();
        UpdateDepositButtonState();
    }

    private void UpdateMemberHeader()
    {
        if (_selectedMember is null)
        {
            SelectedMemberInfoPanel.Visibility = Visibility.Collapsed;
            NoMemberHeaderText.Visibility = Visibility.Visible;
            ClearMemberButton.Visibility = Visibility.Collapsed;
            return;
        }

        SelectedMemberInfoPanel.Visibility = Visibility.Visible;
        NoMemberHeaderText.Visibility = Visibility.Collapsed;
        ClearMemberButton.Visibility = Visibility.Visible;
        SelectedMemberNameText.Text = _selectedMember.Name;
        SelectedMemberPhoneText.Text = _selectedMember.Phone;
        SelectedMemberAssetText.Text = $"余额 ¥{_selectedMember.Balance:N2} · 会员券 ¥{_selectedMember.Coupon:N2}";
    }

    private void UpdateWorkspaceVisibility()
    {
        var hasMember = _selectedMember is not null;
        EmptyMemberBanner.Visibility = hasMember ? Visibility.Collapsed : Visibility.Visible;
        HomeCardsPanel.Visibility = hasMember && _activeTab == WorkspaceTab.Home ? Visibility.Visible : Visibility.Collapsed;
        QuantityPanel.Visibility = hasMember && _activeTab == WorkspaceTab.Quantity ? Visibility.Visible : Visibility.Collapsed;
        AmountPanel.Visibility = hasMember && _activeTab == WorkspaceTab.Amount ? Visibility.Visible : Visibility.Collapsed;
        TargetPanel.Visibility = hasMember && _activeTab == WorkspaceTab.Target ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 数据加载与卡片导航 ----------

    private async Task LoadWorkspaceAsync()
    {
        if (_selectedMember is null) return;
        var memberId = _selectedMember.Id;

        try
        {
            MemberBenefitWorkspaceOverviewDto overview;
            using (BeginScope())
            {
                overview = await _assetService.GetMemberWorkspaceOverviewAsync(memberId);
            }

            _currentOverview = overview;
            SelectedMemberAssetText.Text = $"余额 ¥{overview.MemberBalance:N2} · 会员券 ¥{overview.MemberCoupon:N2}";
            QuantityCardCountText.Text = $"{overview.QuantityRightCount} 项";
            AmountCardBalanceText.Text = $"¥{overview.AmountRemainingTotal:N2}";
            TargetCardCountText.Text = $"{overview.TargetPlanCount} 个";

            _qtyRightRows = overview.QuantityRights.Select(x => new QtyRightRow(x)).ToList();
            QtyRightsGrid.ItemsSource = _qtyRightRows;
            if (_qtyRightRows.Count == 0) QtyOverlay.ShowEmpty("暂无商品寄存", "上方搜索商品并点击「办理寄存」新增寄存。");
            else QtyOverlay.Hide();
            UpdatePreviewQtyPickupButtonState();

            AmtRightsGrid.ItemsSource = overview.AmountRights;
            if (overview.AmountRights.Count == 0) AmtOverlay.ShowEmpty("暂无品牌权益包", "点击下方「购买权益包」为该会员办理。");
            else AmtOverlay.Hide();

            var usableAmt = overview.AmountRights
                .Where(x => x.Status == MemberAmountRight.StatusActive && x.RemainingAmount > 0m)
                .Select(x => new AmtUseRightOption(x))
                .ToList();
            AmtUseRightCombo.ItemsSource = usableAmt;
            AmtUseRightCombo.SelectedIndex = -1;
            ResetAmountDraft();

            TargetPlansGrid.ItemsSource = overview.TargetPlans.Select(x => new TargetPlanRow(x)).ToList();
            if (overview.TargetPlans.Count == 0) TargetOverlay.ShowEmpty("暂无会员升级计划", "点击右上角「建立升级计划」为该会员开通。");
            else TargetOverlay.Hide();

            await LoadActiveHistoryAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权益工作区失败：{ex.Message}");
        }
    }

    private async Task LoadActiveHistoryAsync()
    {
        if (_selectedMember is null) return;
        switch (_activeTab)
        {
            case WorkspaceTab.Quantity:
                await QuantityHistoryControl.LoadAsync(_selectedMember.Id, "QUANTITY");
                break;
            case WorkspaceTab.Amount:
                await AmountHistoryControl.LoadAsync(_selectedMember.Id, "AMOUNT");
                break;
            case WorkspaceTab.Target:
                await TargetHistoryControl.LoadAsync(_selectedMember.Id, "TARGET");
                break;
        }
    }

    private void OnOpenQuantityCard(object sender, MouseButtonEventArgs e)
    {
        _activeTab = WorkspaceTab.Quantity;
        UpdateWorkspaceVisibility();
        _ = LoadActiveHistoryAsync();
    }

    private void OnOpenAmountCard(object sender, MouseButtonEventArgs e)
    {
        _activeTab = WorkspaceTab.Amount;
        UpdateWorkspaceVisibility();
        _ = LoadActiveHistoryAsync();
    }

    private void OnOpenTargetCard(object sender, MouseButtonEventArgs e)
    {
        _activeTab = WorkspaceTab.Target;
        UpdateWorkspaceVisibility();
        _ = LoadActiveHistoryAsync();
    }

    private void OnBackHomeClick(object sender, RoutedEventArgs e)
    {
        _activeTab = WorkspaceTab.Home;
        UpdateWorkspaceVisibility();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadWorkspaceAsync();

    // ==================== P1-4: 商品寄存（1:1 对齐 QuantityBenefitPanel.vue） ====================

    private void OnQtyGoodsSearchChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(QtyGoodsSearchBox.Text);
        QtyGoodsPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        QtyGoodsClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        var kw = QtyGoodsSearchBox.Text.Trim();
        if (kw.Length == 0)
        {
            QtyGoodsPopup.IsOpen = false;
            return;
        }

        var hits = _catalogGoods
            .Where(g => g.MatchesKeyword(kw))
            .Take(15)
            .ToList();
        QtyGoodsSuggestList.ItemsSource = hits;
        QtyGoodsSuggestList.SelectedIndex = hits.Count > 0 ? 0 : -1;
        QtyGoodsPopup.IsOpen = hits.Count > 0;
    }

    private void OnClearQtyGoodsSearchClick(object sender, RoutedEventArgs e)
    {
        QtyGoodsSearchBox.Clear();
        QtyGoodsPopup.IsOpen = false;
        QtyGoodsSearchBox.Focus();
    }

    private void OnQtyGoodsSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { QtyGoodsPopup.IsOpen = false; e.Handled = true; return; }
        if (e.Key == Key.Down && QtyGoodsPopup.IsOpen)
        {
            QtyGoodsSuggestList.SelectedIndex = Math.Min(QtyGoodsSuggestList.SelectedIndex + 1, QtyGoodsSuggestList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && QtyGoodsPopup.IsOpen)
        {
            QtyGoodsSuggestList.SelectedIndex = Math.Max(QtyGoodsSuggestList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var picked = QtyGoodsSuggestList.SelectedItem as GoodsOption ?? (QtyGoodsSuggestList.Items.Count > 0 ? QtyGoodsSuggestList.Items[0] as GoodsOption : null);
            if (picked is not null) AddDepositGoods(picked);
            e.Handled = true;
        }
    }

    private void OnQtyGoodsSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if (QtyGoodsSuggestList.SelectedItem is GoodsOption g) AddDepositGoods(g);
    }

    private void AddDepositGoods(GoodsOption g)
    {
        var existing = _depositItems.FirstOrDefault(x => x.GoodsId == g.Id);
        if (existing is not null) existing.Quantity += 1m;
        else _depositItems.Add(new DepositItemRow(g));

        QtyGoodsPopup.IsOpen = false;
        QtyGoodsSearchBox.Clear();
        QtyDepositCard.Visibility = Visibility.Visible;
        _ = RunDepositTrialAsync(0m);
    }

    private void OnDepositQtyMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row } && row.Quantity > 1m)
        {
            row.Quantity -= 1m;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private void OnDepositQtyPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row })
        {
            row.Quantity += 1m;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private void OnQtyInputGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    private void OnIntegerInputPreview(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(c => !char.IsDigit(c));
    }

    private void OnDecimalInputPreview(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox tb) return;
        foreach (var c in e.Text)
        {
            if (char.IsDigit(c)) continue;
            if (c == '.' && !tb.Text.Contains('.')) continue;
            e.Handled = true;
            return;
        }
    }

    private void OnDepositQtyLostFocus(object sender, RoutedEventArgs e) => CommitDepositQtyInput(sender as TextBox);

    private void OnDepositQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitDepositQtyInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitDepositQtyInput(TextBox? tb)
    {
        if (tb?.DataContext is not DepositItemRow row) return;
        if (!int.TryParse(tb.Text.Trim(), out var qty) || qty < 1)
            qty = 1;
        var changed = row.Quantity != qty;
        row.Quantity = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            _ = RunDepositTrialAsync(0m);
    }

    private void OnDepositRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row })
        {
            _depositItems.Remove(row);
            QtyDepositCard.Visibility = _depositItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private async Task<TrialResult?> RunDepositTrialAsync(decimal manualDiscount)
    {
        if (_selectedMember is null || _depositItems.Count == 0 || _cashierService is null)
        {
            _depositTrial = null;
            QtyDepositSummaryText.Text = string.Empty;
            UpdateDepositButtonState();
            return null;
        }

        try
        {
            TrialResult trial;
            using (BeginScope())
            {
                trial = await _cashierService.TrialAsync(BuildDepositTrialRequest(manualDiscount, null));
            }

            _depositTrial = trial;
            var lineMap = trial.Lines.ToDictionary(x => x.GoodsId);
            foreach (var row in _depositItems)
            {
                if (lineMap.TryGetValue(row.GoodsId, out var l))
                {
                    row.RetailPrice = l.RetailPrice;
                    row.MemberPrice = l.MemberPrice;
                    row.MemberCoupon = PosMath.RoundHalfUp(l.CouponAmount * l.Quantity);
                    row.SubTotal = l.SubTotal;
                }
            }

            QtyDepositSummaryText.Text = $"已选 {_depositItems.Sum(x => x.Quantity):0} 件 · 应收 ¥{trial.FinalPayAmount:N2}";
            UpdateDepositButtonState();
            return trial;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"寄存试算失败：{ex.Message}");
            return null;
        }
    }

    private TrialRequest BuildDepositTrialRequest(decimal manualDiscount, IReadOnlyList<PaymentRequest>? payments) => new(
        _depositItems.Select(x => new CartLineRequest(
            x.GoodsId, x.Name, x.BrandId, x.Barcode, x.Quantity,
            x.MemberPrice, 0m, x.IsDiscountParticipable, x.IsCombo, x.CategoryId, x.CategoryName)).ToList(),
        _selectedMember?.Id,
        0, null, manualDiscount, false, payments);

    private void UpdateDepositButtonState()
    {
        AddQuantityButton.IsEnabled = CanEdit && _depositItems.Count > 0 && _depositTrial is not null && _cashierService is not null;
    }

    private void UpdatePreviewQtyPickupButtonState()
    {
        PreviewQtyPickupButton.IsEnabled = CanEdit && _qtyRightRows.Any(r => r.PickupQty > 0m);
    }

    private async void OnConfirmDepositClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || _depositTrial is null || _cashierService is null) return;

        // 复用前台 POS 混合收银工作站（CheckoutDialog），不另起第二套收银界面
        var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
        var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
        var ctx = new CheckoutDialogContext(
            BaseFinalPay: _depositTrial.FinalPayAmount,
            CouponDeduct: _depositTrial.ActualCouponDeduct,
            ParticipatingAmount: _depositTrial.ParticipatingAmount,
            TotalQuantity: _depositItems.Sum(x => x.Quantity),
            MemberId: _selectedMember.Id,
            MemberName: _selectedMember.Name,
            MemberPhone: _selectedMember.Phone,
            MemberBalance: balance,
            MemberCoupon: coupon,
            MemberVoucherCount: _selectedMember.VoucherCount,
            AvailableCoupons: [],
            PaySubTags: _paySubTags,
            TargetPlanOptions: [],
            CartBrandLines: [],
            WindowTitle: "商品寄存 · 混合收银工作站",
            TopNoticeText: "寄存确认收入并生成正式订单，但不会扣减实体库存。",
            HideTargetPlanSection: true,
            ConfirmButtonText: "确认寄存 [空格]");

        var dlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        _isSubmitting = true;
        AddQuantityButton.IsEnabled = false;
        try
        {
            var reqNo = $"QDP{DateTime.Now:yyyyMMddHHmmss}{Random.Shared.Next(0, 10000):D4}";
            var trialReq = BuildDepositTrialRequest(dlg.Result.ManualDeduct, dlg.Result.Payments) with
            {
                WaiveCoupon = dlg.Result.WaiveCoupon,
                VoucherCount = dlg.Result.VoucherCount,
                VoucherRule = dlg.Result.VoucherRule
            };
            CheckoutResult res;
            using (BeginScope())
            {
                res = await _cashierService.CheckoutDeferredQuantityAsync(new CheckoutRequest(
                    reqNo, trialReq, "商品寄存单", _selectedMember.Name));
            }

            _depositItems.Clear();
            _depositTrial = null;
            QtyDepositCard.Visibility = Visibility.Collapsed;
            QtyDepositSummaryText.Text = string.Empty;

            FeedbackBar.Show(FeedbackLevel.Success, $"商品已寄存（订单号 {res.OrderNo}，已确认收入、未扣减实体库存）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"办理寄存失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            UpdateDepositButtonState();
        }
    }

    private void OnRightPickupMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QtyRightRow row } && row.PickupQty > 0m)
        {
            row.PickupQty = Math.Max(0m, row.PickupQty - 1m);
            UpdatePreviewQtyPickupButtonState();
        }
    }

    private void OnRightPickupPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QtyRightRow row } && row.PickupQty < row.RemainingQty)
        {
            row.PickupQty = Math.Min(row.RemainingQty, row.PickupQty + 1m);
            UpdatePreviewQtyPickupButtonState();
        }
    }

    private void OnRightPickupLostFocus(object sender, RoutedEventArgs e) => CommitRightPickupInput(sender as TextBox);

    private void OnRightPickupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitRightPickupInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitRightPickupInput(TextBox? tb)
    {
        if (tb?.DataContext is not QtyRightRow row) return;
        if (!decimal.TryParse(tb.Text.Trim(), out var qty) || qty < 0m)
            qty = 0m;
        qty = Math.Clamp(PosMath.RoundHalfUp(qty), 0m, row.RemainingQty);
        var changed = row.PickupQty != qty;
        row.PickupQty = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            UpdatePreviewQtyPickupButtonState();
    }

    private async void OnPreviewQtyPickupClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null) return;
        var lines = _qtyRightRows
            .Where(r => r.PickupQty > 0m)
            .Select(r => new QuantityPickupLineInput(r.Source.Id, r.PickupQty))
            .ToList();
        if (lines.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请填写至少一项提货数量。");
            return;
        }

        _isSubmitting = true;
        PreviewQtyPickupButton.IsEnabled = false;
        try
        {
            QuantityPickupPreviewDto preview;
            using (BeginScope())
            {
                preview = await _assetService.PreviewQuantityPickupAsync(_selectedMember.Id, lines);
            }

            var dlg = new QuantityPickupPreviewWindow(preview) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;

            BatchPickupQuantityResult batchRes;
            using (BeginScope())
            {
                batchRes = await _assetService.BatchPickupQuantityRightsAsync(
                    new BatchPickupQuantityRequest(_selectedMember.Id, lines, "商品寄存提货"));
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"提货成功（提货单号 {batchRes.PickupNo}，共 {batchRes.Lines.Count} 项商品已出库）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"提货失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            UpdatePreviewQtyPickupButtonState();
        }
    }

    // ==================== P1-5: 品牌权益包（购买与补差均复用 CheckoutDialog，预览与确认合并为「预览提货」） ====================

    private async void OnAddAmountClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit) return;
        _isSubmitting = true;
        AddAmountButton.IsEnabled = false;
        try
        {
            List<BrandAmountPackageDto> pkgs;
            using (BeginScope())
            {
                pkgs = (await _assetService.ListAmountPackagesAsync()).Where(p => p.Enabled).ToList();
            }

            if (pkgs.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "暂无启用的品牌权益包，请先在后台「品牌权益包配置」中添加。");
                return;
            }

            // 1. 选择权益包
            var picker = new AmountPackagePickerDialog(pkgs) { Owner = Window.GetWindow(this) };
            if (picker.ShowDialog() != true || picker.SelectedPackage is not { } pkg) return;

            // 2. 复用前台 POS 混合收银工作站（CheckoutDialog）完成组合支付
            var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
            var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
            var ctx = new CheckoutDialogContext(
                BaseFinalPay: pkg.SalePrice,
                CouponDeduct: 0m,
                ParticipatingAmount: 0m,
                TotalQuantity: 1m,
                MemberId: _selectedMember.Id,
                MemberName: _selectedMember.Name,
                MemberPhone: _selectedMember.Phone,
                MemberBalance: balance,
                MemberCoupon: coupon,
                MemberVoucherCount: _selectedMember.VoucherCount,
                AvailableCoupons: [],
                PaySubTags: _paySubTags,
                WindowTitle: "购买品牌权益包 · 混合收银工作站",
                TopNoticeText: $"品牌权益包：{pkg.BrandName} / {pkg.Name}（面额 ¥{pkg.FaceAmount:N2}，售价 ¥{pkg.SalePrice:N2}）",
                HideTargetPlanSection: true,
                ConfirmButtonText: "确认购买 [空格]",
                HideVoucherSection: true,
                HideManualDiscount: true);

            var checkoutDlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
            if (checkoutDlg.ShowDialog() != true || checkoutDlg.Result is null) return;

            var reqNo = $"AR{DateTime.Now:yyyyMMddHHmmss}{Random.Shared.Next(0, 10000):D4}";
            using (BeginScope())
            {
                await _assetService.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
                    _selectedMember.Id, pkg.BrandId, pkg.Id, pkg.Name,
                    pkg.FaceAmount, pkg.SalePrice, pkg.SalePrice,
                    reqNo, $"购买品牌权益包【{pkg.Name}】", null,
                    Payments: checkoutDlg.Result.Payments));
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"权益包购买成功（凭证号 {reqNo}）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"购买权益包失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            AddAmountButton.IsEnabled = CanEdit;
        }
    }

    private void OnAmtUseRightChanged(object sender, SelectionChangedEventArgs e)
    {
        ResetAmountDraft();
        AmtGoodsSearchWrapper.Visibility = AmtUseRightCombo.SelectedItem is AmtUseRightOption ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetAmountDraft()
    {
        _amtDraftItems.Clear();
        AmtPickupDraftGrid.Visibility = Visibility.Collapsed;
        AmtActionRow.Visibility = Visibility.Collapsed;
    }

    private void OnAmtGoodsSearchChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(AmtGoodsSearchBox.Text);
        AmtGoodsPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        AmtGoodsClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        var kw = AmtGoodsSearchBox.Text.Trim();
        if (kw.Length == 0 || AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected)
        {
            AmtGoodsPopup.IsOpen = false;
            return;
        }

        var hits = _catalogGoods
            .Where(g => g.BrandId == selected.Right.BrandId && g.MatchesKeyword(kw))
            .Take(15)
            .ToList();
        AmtGoodsSuggestList.ItemsSource = hits;
        AmtGoodsSuggestList.SelectedIndex = hits.Count > 0 ? 0 : -1;
        AmtGoodsPopup.IsOpen = hits.Count > 0;
    }

    private void OnClearAmtGoodsSearchClick(object sender, RoutedEventArgs e)
    {
        AmtGoodsSearchBox.Clear();
        AmtGoodsPopup.IsOpen = false;
        AmtGoodsSearchBox.Focus();
    }

    private void OnAmtGoodsSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AmtGoodsPopup.IsOpen = false; e.Handled = true; return; }
        if (e.Key == Key.Down && AmtGoodsPopup.IsOpen)
        {
            AmtGoodsSuggestList.SelectedIndex = Math.Min(AmtGoodsSuggestList.SelectedIndex + 1, AmtGoodsSuggestList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && AmtGoodsPopup.IsOpen)
        {
            AmtGoodsSuggestList.SelectedIndex = Math.Max(AmtGoodsSuggestList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var picked = AmtGoodsSuggestList.SelectedItem as GoodsOption ?? (AmtGoodsSuggestList.Items.Count > 0 ? AmtGoodsSuggestList.Items[0] as GoodsOption : null);
            if (picked is not null) AddAmountDraftGoods(picked);
            e.Handled = true;
        }
    }

    private void OnAmtGoodsSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if (AmtGoodsSuggestList.SelectedItem is GoodsOption g) AddAmountDraftGoods(g);
    }

    private void AddAmountDraftGoods(GoodsOption g)
    {
        if (AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected) return;
        if (selected.Right.BrandId > 0 && g.BrandId != selected.Right.BrandId)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该商品不属于所选权益包品牌。");
            return;
        }

        var existing = _amtDraftItems.FirstOrDefault(x => x.GoodsId == g.Id);
        if (existing is not null) existing.Quantity += 1m;
        else _amtDraftItems.Add(new AmtDraftItemRow(g));

        AmtGoodsPopup.IsOpen = false;
        AmtGoodsSearchBox.Clear();
        InvalidateAmountPreview();
    }

    private void OnAmtDraftMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row } && row.Quantity > 1m)
        {
            row.Quantity -= 1m;
            InvalidateAmountPreview();
        }
    }

    private void OnAmtDraftPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row })
        {
            row.Quantity += 1m;
            InvalidateAmountPreview();
        }
    }

    private void OnAmtDraftQtyLostFocus(object sender, RoutedEventArgs e) => CommitAmtDraftQtyInput(sender as TextBox);

    private void OnAmtDraftQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitAmtDraftQtyInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitAmtDraftQtyInput(TextBox? tb)
    {
        if (tb?.DataContext is not AmtDraftItemRow row) return;
        if (!int.TryParse(tb.Text.Trim(), out var qty) || qty < 1)
            qty = 1;
        var changed = row.Quantity != qty;
        row.Quantity = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            InvalidateAmountPreview();
    }

    private void OnAmtDraftRemove(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row })
        {
            _amtDraftItems.Remove(row);
            InvalidateAmountPreview();
        }
    }

    private void InvalidateAmountPreview()
    {
        AmtPickupDraftGrid.Visibility = _amtDraftItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AmtActionRow.Visibility = _amtDraftItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewAmtPickupButton.IsEnabled = CanEdit && _amtDraftItems.Count > 0;
    }

    private async void OnPreviewAmtPickupClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit || AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected || _amtDraftItems.Count == 0) return;

        _isSubmitting = true;
        PreviewAmtPickupButton.IsEnabled = false;
        try
        {
            var lines = _amtDraftItems.Select(x => new AmountPickupLineInput(x.GoodsId, x.Quantity)).ToList();
            AmountPickupPreviewDto prev;
            using (BeginScope())
            {
                prev = await _assetService.PreviewAmountPickupAsync(_selectedMember.Id, selected.Right.Id, lines);
            }

            // 1. 弹窗展示提货预览（商品明细 + 商品金额/权益抵扣/补差/余额后）
            var previewDlg = new AmountPickupPreviewWindow(prev) { Owner = Window.GetWindow(this) };
            if (previewDlg.ShowDialog() != true) return;

            // 2. 若需补差，复用前台 POS 混合收银工作站（CheckoutDialog）完成补差组合支付
            IReadOnlyList<PaymentRequest>? supplementPayments = null;
            if (prev.SupplementAmount > 0m)
            {
                var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
                var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
                var ctx = new CheckoutDialogContext(
                    BaseFinalPay: prev.SupplementAmount,
                    CouponDeduct: 0m,
                    ParticipatingAmount: 0m,
                    TotalQuantity: _amtDraftItems.Sum(x => x.Quantity),
                    MemberId: _selectedMember.Id,
                    MemberName: _selectedMember.Name,
                    MemberPhone: _selectedMember.Phone,
                    MemberBalance: balance,
                    MemberCoupon: coupon,
                    MemberVoucherCount: _selectedMember.VoucherCount,
                    AvailableCoupons: [],
                    PaySubTags: _paySubTags,
                    WindowTitle: "权益提货补差 · 混合收银工作站",
                    TopNoticeText: $"商品总额 ¥{prev.GoodsAmount:N2}，权益抵扣 ¥{prev.RightDeductAmount:N2}，本次需补差 ¥{prev.SupplementAmount:N2}。",
                    HideTargetPlanSection: true,
                    ConfirmButtonText: "确认补差并提货 [空格]",
                    HideVoucherSection: true,
                    HideManualDiscount: true);

                var checkoutDlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
                if (checkoutDlg.ShowDialog() != true || checkoutDlg.Result is null) return;
                supplementPayments = checkoutDlg.Result.Payments;
            }

            // 3. 原子提交提货与出库
            BatchPickupAmountResult res;
            using (BeginScope())
            {
                res = await _assetService.BatchPickupAmountRightAsync(new BatchPickupAmountRequest(
                    _selectedMember.Id, selected.Right.Id, lines, supplementPayments, "品牌权益包提货"));
            }

            FeedbackBar.Show(FeedbackLevel.Success,
                res.SupplementAmount > 0m
                    ? $"提货成功（{res.PickupNo}）：权益抵扣 ¥{res.RightDeductAmount:N2}，补差 ¥{res.SupplementAmount:N2}。"
                    : $"提货成功（{res.PickupNo}）：权益抵扣 ¥{res.RightDeductAmount:N2}。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"权益提货失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            InvalidateAmountPreview();
        }
    }

    // ==================== P1-6: 会员升级计划（1:1 对齐 TargetBenefitPanel.vue） ====================

    private async void OnAddTargetClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit) return;
        _isSubmitting = true;
        AddTargetButton.IsEnabled = false;
        try
        {
            List<BrandBenefitTierDto> tiers;
            using (BeginScope())
            {
                tiers = (await _assetService.ListBenefitTiersAsync(benefitType: BrandBenefitTier.TypeTarget))
                    .Where(t => t.Enabled)
                    .ToList();
            }

            if (tiers.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "暂无启用的升级目标档位，请先在后台「品牌权益档位」中配置 TARGET 档位。");
                return;
            }

            var dlg = new TargetPlanCreateDialog(tiers) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || dlg.SelectedTier is not { } tier) return;

            using (BeginScope())
            {
                await _assetService.CreateTargetPlanAsync(new CreateTargetPlanRequest(
                    _selectedMember.Id, tier.BrandId, tier.Id, tier.Name,
                    tier.TargetAmount, tier.UpgradeLevelCode!, dlg.Reason, null,
                    InitialProgress: dlg.InitialProgress));
            }

            FeedbackBar.Show(FeedbackLevel.Success, "升级计划已建立。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"建立升级计划失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            AddTargetButton.IsEnabled = CanEdit;
        }
    }

    private async void OnTargetCancelClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || !CanEdit || sender is not FrameworkElement { DataContext: TargetPlanRow row }) return;
        var dlg = new TargetPlanCancelDialog($"{row.BrandName} · {row.PlanName}（当前 ¥{row.CurrentAmount:N2} / 目标 ¥{row.TargetAmount:N2}）")
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() != true) return;

        _isSubmitting = true;
        try
        {
            using (BeginScope())
            {
                await _assetService.CancelTargetPlanAsync(row.Source.Id, dlg.CancelReason);
            }
            FeedbackBar.Show(FeedbackLevel.Success, "升级计划已取消。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"取消升级计划失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
        }
    }

    // ==================== 辅助视图行 ====================

    private sealed record GoodsOption(
        long Id, long? BrandId, long? CategoryId, string? CategoryName,
        string Name, string Barcode, string MnemonicCode, decimal SalePrice, decimal Stock,
        bool IsCombo, bool IsDiscountParticipable)
    {
        public string SubText => $"{Barcode} · ¥{SalePrice:N2} · 库存 {Stock:0.##}";

        public bool MatchesKeyword(string kw) =>
            Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
            Barcode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(MnemonicCode) && MnemonicCode.Contains(kw, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class DepositItemRow : INotifyPropertyChanged
    {
        private decimal _quantity = 1m;
        private decimal _retailPrice;
        private decimal _memberPrice;
        private decimal _memberCoupon;
        private decimal _subTotal;

        public DepositItemRow(GoodsOption g)
        {
            GoodsId = g.Id;
            BrandId = g.BrandId;
            CategoryId = g.CategoryId;
            CategoryName = g.CategoryName;
            Name = g.Name;
            Barcode = g.Barcode;
            IsCombo = g.IsCombo;
            IsDiscountParticipable = g.IsDiscountParticipable;
            _retailPrice = g.SalePrice;
            _memberPrice = g.SalePrice;
            _subTotal = g.SalePrice;
        }

        public long GoodsId { get; }
        public long? BrandId { get; }
        public long? CategoryId { get; }
        public string? CategoryName { get; }
        public string Name { get; }
        public string Barcode { get; }
        public bool IsCombo { get; }
        public bool IsDiscountParticipable { get; }

        public decimal Quantity { get => _quantity; set { _quantity = value; OnChanged(nameof(Quantity)); } }
        public decimal RetailPrice { get => _retailPrice; set { _retailPrice = value; OnChanged(nameof(RetailPrice)); } }
        public decimal MemberPrice { get => _memberPrice; set { _memberPrice = value; OnChanged(nameof(MemberPrice)); } }
        public decimal MemberCoupon { get => _memberCoupon; set { _memberCoupon = value; OnChanged(nameof(MemberCoupon)); } }
        public decimal SubTotal { get => _subTotal; set { _subTotal = value; OnChanged(nameof(SubTotal)); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class QtyRightRow : INotifyPropertyChanged
    {
        private decimal _pickupQty;
        public QtyRightRow(MemberQuantityRightDto source) => Source = source;
        public MemberQuantityRightDto Source { get; }
        public string DisplayGoodsName => !string.IsNullOrWhiteSpace(Source.GoodsName) ? Source.GoodsName : Source.TierName;
        public decimal TotalQty => Source.TotalQty;
        public decimal RemainingQty => Source.RemainingQty;
        public decimal PickedQty => Math.Max(0m, Source.TotalQty - Source.RemainingQty);
        public string StatusText => Source.StatusText;
        public decimal PickupQty { get => _pickupQty; set { _pickupQty = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PickupQty))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record AmtUseRightOption(MemberAmountRightDto Right)
    {
        public string DisplayText => $"{Right.BrandName} / {Right.PackageName} / 余额 ¥{Right.RemainingAmount:N2}";
    }

    private sealed class AmtDraftItemRow : INotifyPropertyChanged
    {
        private decimal _quantity = 1m;
        public AmtDraftItemRow(GoodsOption g)
        {
            GoodsId = g.Id;
            Name = g.Name;
            Barcode = g.Barcode;
        }
        public long GoodsId { get; }
        public string Name { get; }
        public string Barcode { get; }
        public decimal Quantity { get => _quantity; set { _quantity = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Quantity))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class TargetPlanRow
    {
        public TargetPlanRow(MemberTargetPlanDto source) => Source = source;
        public MemberTargetPlanDto Source { get; }
        public string BrandName => Source.BrandName;
        public string PlanName => Source.PlanName;
        public decimal TargetAmount => Source.TargetAmount;
        public decimal CurrentAmount => Source.CurrentAmount;
        public decimal RemainingAmount => Math.Max(0m, Source.TargetAmount - Source.CurrentAmount);
        public string StatusText => Source.StatusText;
        public Visibility CancelVisibility => Source.Status == MemberTargetPlan.StatusActive ? Visibility.Visible : Visibility.Collapsed;
    }
}
