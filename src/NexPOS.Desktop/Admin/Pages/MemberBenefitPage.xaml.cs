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
