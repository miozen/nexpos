using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public enum MemberBenefitActionKind
{
    PurchaseQuantity,
    PickupQuantity,
    PurchaseAmount,
    PickupAmount,
    CreateTargetPlan,
    RecordTargetContribution
}

public partial class MemberBenefitActionWindow : Window
{
    private readonly MemberBenefitActionKind _kind;
    private readonly MemberAssetBenefitService _assetService;
    private readonly MemberManagementService _memberService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly long _targetRecordId;
    private readonly long _fixedBrandId;
    private readonly bool _useCashierSession;
    private readonly long? _preselectedMemberId;

    private List<BrandBenefitTierDto> _allTiers = [];
    private List<BrandAmountPackageDto> _allPackages = [];
    private List<ProductItem> _allProducts = [];
    private bool _ready;

    public string? ResultMessage { get; private set; }

    public MemberBenefitActionWindow(
        MemberBenefitActionKind kind,
        MemberAssetBenefitService assetService,
        MemberManagementService memberService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        long targetRecordId = 0,
        long fixedBrandId = 0,
        string? headerTitle = null,
        string? headerSub = null,
        bool useCashierSession = false,
        long? preselectedMemberId = null)
    {
        InitializeComponent();
        _kind = kind;
        _assetService = assetService;
        _memberService = memberService;
        _goodsService = goodsService;
        _session = session;
        _targetRecordId = targetRecordId;
        _fixedBrandId = fixedBrandId;
        _useCashierSession = useCashierSession;
        _preselectedMemberId = preselectedMemberId;

        if (!string.IsNullOrWhiteSpace(headerTitle))
        {
            HeaderCard.Visibility = Visibility.Visible;
            HeaderTitleText.Text = headerTitle;
            HeaderSubText.Text = headerSub ?? string.Empty;
        }

        ConfigureLayout();
        _ready = true;
        Loaded += async (_, _) => await LoadLookupsAsync();
    }

    private void ConfigureLayout()
    {
        MemberRow.Visibility = Visibility.Collapsed;
        BrandRow.Visibility = Visibility.Collapsed;
        TemplateRow.Visibility = Visibility.Collapsed;
        GoodsRow.Visibility = Visibility.Collapsed;
        NameRow.Visibility = Visibility.Collapsed;
        ExtraSelectRow.Visibility = Visibility.Collapsed;
        SecondaryLabel.Visibility = Visibility.Visible;
        SecondaryBox.Visibility = Visibility.Visible;

        switch (_kind)
        {
            case MemberBenefitActionKind.PurchaseQuantity:
                Title = "办理会员数量权益";
                MemberRow.Visibility = BrandRow.Visibility = TemplateRow.Visibility = NameRow.Visibility = Visibility.Visible;
                TemplateLabel.Text = "数量档位";
                NameLabel.Text = "权益名称 *";
                PrimaryLabel.Text = "包含件数 *";
                SecondaryLabel.Text = "实付金额";
                PrimaryBox.Text = "10";
                SecondaryBox.Text = "0.00";
                break;

            case MemberBenefitActionKind.PickupQuantity:
                Title = "数量权益提货";
                GoodsRow.Visibility = Visibility.Visible;
                PrimaryLabel.Text = "提货数量 *";
                PrimaryBox.Text = "1";
                SecondaryLabel.Visibility = SecondaryBox.Visibility = Visibility.Collapsed;
                break;

            case MemberBenefitActionKind.PurchaseAmount:
                Title = "办理会员金额权益包";
                MemberRow.Visibility = BrandRow.Visibility = TemplateRow.Visibility = NameRow.Visibility = Visibility.Visible;
                TemplateLabel.Text = "金额权益包";
                NameLabel.Text = "权益包名 *";
                PrimaryLabel.Text = "可提面额 *";
                SecondaryLabel.Text = "实付金额";
                PrimaryBox.Text = "1000.00";
                SecondaryBox.Text = "880.00";
                break;

            case MemberBenefitActionKind.PickupAmount:
                Title = "金额权益提货";
                GoodsRow.Visibility = ExtraSelectRow.Visibility = Visibility.Visible;
                PrimaryLabel.Text = "提货数量 *";
                SecondaryLabel.Text = "货值金额 *";
                ExtraSelectLabel.Text = "超额补差方式";
                PrimaryBox.Text = "1";
                SecondaryBox.Text = "0.00";
                break;

            case MemberBenefitActionKind.CreateTargetPlan:
                Title = "建立会员升级计划";
                MemberRow.Visibility = BrandRow.Visibility = TemplateRow.Visibility = NameRow.Visibility = ExtraSelectRow.Visibility = Visibility.Visible;
                TemplateLabel.Text = "升级档位";
                NameLabel.Text = "计划名称 *";
                PrimaryLabel.Text = "目标金额 *";
                SecondaryLabel.Text = "初始进度";
                ExtraSelectLabel.Text = "达标等级 *";
                PrimaryBox.Text = "1000.00";
                SecondaryBox.Text = "0.00";
                break;

            case MemberBenefitActionKind.RecordTargetContribution:
                Title = "录入目标升级进度";
                PrimaryLabel.Text = "本次金额 *";
                SecondaryLabel.Text = "关联单号";
                PrimaryBox.Text = "100.00";
                SecondaryBox.Text = string.Empty;
                break;
        }
    }

    private IDisposable? BeginScope() => _useCashierSession ? null : _session.BeginAdminScope();

    private async Task LoadLookupsAsync()
    {
        try
        {
            using (BeginScope())
            {
                if (MemberRow.Visibility == Visibility.Visible)
                {
                    var members = await _memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 200));
                    var list = members.Items.Select(m => new SelectOption(m.Id, m.Code, $"{m.Name}（{m.Phone}）")).ToList();
                    MemberCombo.ItemsSource = list;
                    if (_preselectedMemberId.HasValue)
                    {
                        var matched = list.FirstOrDefault(x => x.Id == _preselectedMemberId.Value);
                        if (matched is not null)
                        {
                            MemberCombo.SelectedItem = matched;
                            MemberCombo.IsEnabled = false;
                        }
                        else if (list.Count > 0)
                        {
                            MemberCombo.SelectedIndex = 0;
                        }
                    }
                    else if (list.Count > 0)
                    {
                        MemberCombo.SelectedIndex = 0;
                    }
                }

                if (BrandRow.Visibility == Visibility.Visible)
                {
                    var brands = (await _goodsService.GetCatalogAsync()).Brands;
                    BrandCombo.ItemsSource = brands;
                    _allTiers = await _assetService.ListBenefitTiersAsync();
                    _allPackages = await _assetService.ListAmountPackagesAsync();
                    if (brands.Count > 0) BrandCombo.SelectedIndex = 0;
                }

                if (GoodsRow.Visibility == Visibility.Visible)
                {
                    var allGoods = (await _goodsService.GetCatalogAsync()).Products;
                    var goods = _fixedBrandId > 0
                        ? allGoods.Where(g => g.BrandId == _fixedBrandId).ToList()
                        : allGoods.ToList();
                    _allProducts = goods.Select(g => new ProductItem(g.Id, g.Name, g.Barcode, g.SalePrice, g.Stock)).ToList();
                    GoodsCombo.ItemsSource = _allProducts;
                    if (_allProducts.Count > 0) GoodsCombo.SelectedIndex = 0;
                }

                if (_kind == MemberBenefitActionKind.CreateTargetPlan)
                {
                    var levels = await _goodsService.ListMemberLevelsAsync();
                    var opts = levels.Select(l => new SelectOption(l.Id, l.LevelCode, $"{l.DisplayName} ({l.LevelCode})")).ToList();
                    ExtraSelectCombo.ItemsSource = opts;
                    if (opts.Count > 0) ExtraSelectCombo.SelectedIndex = 0;
                }
                else if (_kind == MemberBenefitActionKind.PickupAmount)
                {
                    var methods = new List<SelectOption>
                    {
                        new(1, "CASH", "现金补差"),
                        new(2, "AGGREGATE", "聚合扫码补差"),
                        new(3, "BALANCE", "会员余额补差")
                    };
                    ExtraSelectCombo.ItemsSource = methods;
                    ExtraSelectCombo.SelectedIndex = 0;
                }
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载基础资料失败：{ex.Message}";
        }
    }

    private void OnBrandChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || BrandCombo.SelectedItem is not ProductBrandView brand) return;
        if (_kind == MemberBenefitActionKind.PurchaseQuantity)
        {
            var opts = _allTiers
                .Where(t => t.Enabled && t.BrandId == brand.Id && t.BenefitType == BrandBenefitTier.TypeQuantity)
                .Select(t => new SelectOption(t.Id, t.Name, $"{t.Name}（{t.TargetQuantity:0.##}件 / ¥{t.SalePrice:0.00}）", t))
                .ToList();
            TemplateCombo.ItemsSource = opts;
            if (opts.Count > 0) TemplateCombo.SelectedIndex = 0;
        }
        else if (_kind == MemberBenefitActionKind.PurchaseAmount)
        {
            var opts = _allPackages
                .Where(p => p.Enabled && p.BrandId == brand.Id)
                .Select(p => new SelectOption(p.Id, p.Name, $"{p.Name}（面额¥{p.FaceAmount:0.00} / 售价¥{p.SalePrice:0.00}）", p))
                .ToList();
            TemplateCombo.ItemsSource = opts;
            if (opts.Count > 0) TemplateCombo.SelectedIndex = 0;
        }
        else if (_kind == MemberBenefitActionKind.CreateTargetPlan)
        {
            var opts = _allTiers
                .Where(t => t.Enabled && t.BrandId == brand.Id && t.BenefitType == BrandBenefitTier.TypeTarget)
                .Select(t => new SelectOption(t.Id, t.Name, $"{t.Name}（满¥{t.TargetAmount:0.00} → {t.UpgradeLevelName}）", t))
                .ToList();
            TemplateCombo.ItemsSource = opts;
            if (opts.Count > 0) TemplateCombo.SelectedIndex = 0;
        }
    }

    private void OnTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || TemplateCombo.SelectedItem is not SelectOption opt) return;
        if (opt.Payload is BrandBenefitTierDto tier)
        {
            NameBox.Text = tier.Name;
            if (_kind == MemberBenefitActionKind.PurchaseQuantity)
            {
                PrimaryBox.Text = tier.TargetQuantity.ToString("0.##", CultureInfo.InvariantCulture);
                SecondaryBox.Text = tier.SalePrice.ToString("0.00", CultureInfo.InvariantCulture);
            }
            else if (_kind == MemberBenefitActionKind.CreateTargetPlan)
            {
                PrimaryBox.Text = tier.TargetAmount.ToString("0.00", CultureInfo.InvariantCulture);
                if (ExtraSelectCombo.ItemsSource is IEnumerable<SelectOption> levels && !string.IsNullOrWhiteSpace(tier.UpgradeLevelCode))
                {
                    ExtraSelectCombo.SelectedItem = levels.FirstOrDefault(l => string.Equals(l.Code, tier.UpgradeLevelCode, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
        else if (opt.Payload is BrandAmountPackageDto pkg)
        {
            NameBox.Text = pkg.Name;
            PrimaryBox.Text = pkg.FaceAmount.ToString("0.00", CultureInfo.InvariantCulture);
            SecondaryBox.Text = pkg.SalePrice.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    private void OnGoodsChanged(object sender, SelectionChangedEventArgs e) => RecalcAmountPickupPrice();
    private void OnPrimaryChanged(object sender, TextChangedEventArgs e) => RecalcAmountPickupPrice();

    private void RecalcAmountPickupPrice()
    {
        if (!_ready || _kind != MemberBenefitActionKind.PickupAmount) return;
        if (GoodsCombo.SelectedItem is ProductItem g &&
            decimal.TryParse(PrimaryBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var qty) && qty > 0m)
        {
            SecondaryBox.Text = (g.SalePrice * qty).ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    private async void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        SubmitButton.IsEnabled = false;
        var op = _useCashierSession
            ? (_session.CashierUser?.Username ?? _session.Current?.Username ?? "cashier")
            : (_session.AdminUser?.Username ?? _session.Current?.Username ?? "admin");

        try
        {
            using (BeginScope())
            {
                switch (_kind)
                {
                    case MemberBenefitActionKind.PurchaseQuantity:
                    {
                        var member = RequireOption(MemberCombo, "请选择会员。");
                        if (BrandCombo.SelectedItem is not ProductBrandView brand) throw new BusinessException(BizErrorCode.ValidationFailed, "请选择所属品牌。");
                        var qty = ParsePositive(PrimaryBox.Text, "包含件数");
                        decimal.TryParse(SecondaryBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pay);
                        var tpl = TemplateCombo.SelectedItem as SelectOption;
                        await _assetService.PurchaseQuantityRightAsync(new PurchaseQuantityRightRequest(
                            member.Id, brand.Id, tpl?.Id, NameBox.Text.Trim(), null, qty, pay, pay,
                            $"QR-{Guid.NewGuid():N}"[..24], RemarkBox.Text.Trim(), op));
                        ResultMessage = "已成功办理会员数量权益。";
                        break;
                    }
                    case MemberBenefitActionKind.PickupQuantity:
                    {
                        if (GoodsCombo.SelectedItem is not ProductItem goods) throw new BusinessException(BizErrorCode.ValidationFailed, "请选择提货商品。");
                        var qty = ParsePositive(PrimaryBox.Text, "提货数量");
                        var pickup = await _assetService.PickupQuantityRightAsync(new PickupQuantityRightRequest(
                            _targetRecordId, goods.Id, qty, RemarkBox.Text.Trim(), op));
                        ResultMessage = $"数量权益提货成功（单号 {pickup.PickupNo}），已同步扣减商品库存。";
                        break;
                    }
                    case MemberBenefitActionKind.PurchaseAmount:
                    {
                        var member = RequireOption(MemberCombo, "请选择会员。");
                        if (BrandCombo.SelectedItem is not ProductBrandView brand) throw new BusinessException(BizErrorCode.ValidationFailed, "请选择所属品牌。");
                        var face = ParsePositive(PrimaryBox.Text, "可提面额");
                        decimal.TryParse(SecondaryBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pay);
                        var tpl = TemplateCombo.SelectedItem as SelectOption;
                        await _assetService.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
                            member.Id, brand.Id, tpl?.Id, NameBox.Text.Trim(), face, pay, pay,
                            $"AR-{Guid.NewGuid():N}"[..24], RemarkBox.Text.Trim(), op));
                        ResultMessage = "已成功办理会员金额权益包。";
                        break;
                    }
                    case MemberBenefitActionKind.PickupAmount:
                    {
                        if (GoodsCombo.SelectedItem is not ProductItem goods) throw new BusinessException(BizErrorCode.ValidationFailed, "请选择提货商品。");
                        var qty = ParsePositive(PrimaryBox.Text, "提货数量");
                        var goodsAmt = ParsePositive(SecondaryBox.Text, "货值金额");
                        var method = (ExtraSelectCombo.SelectedItem as SelectOption)?.Code ?? "CASH";
                        var pickup = await _assetService.PickupAmountRightAsync(new PickupAmountRightRequest(
                            _targetRecordId, goods.Id, qty, goodsAmt, method, RemarkBox.Text.Trim(), op));
                        ResultMessage = pickup.MakeupPayAmount > 0m
                            ? $"金额权益提货成功（{pickup.PickupNo}）：扣减权益¥{pickup.DeductedRightAmount:0.00}，补差¥{pickup.MakeupPayAmount:0.00}。"
                            : $"金额权益提货成功（{pickup.PickupNo}）：扣减权益¥{pickup.DeductedRightAmount:0.00}。";
                        break;
                    }
                    case MemberBenefitActionKind.CreateTargetPlan:
                    {
                        var member = RequireOption(MemberCombo, "请选择会员。");
                        if (BrandCombo.SelectedItem is not ProductBrandView brand) throw new BusinessException(BizErrorCode.ValidationFailed, "请选择所属品牌。");
                        var targetAmt = ParsePositive(PrimaryBox.Text, "目标金额");
                        decimal.TryParse(SecondaryBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var initProgress);
                        var level = RequireOption(ExtraSelectCombo, "请选择达标升级等级。");
                        var tpl = TemplateCombo.SelectedItem as SelectOption;
                        await _assetService.CreateTargetPlanAsync(new CreateTargetPlanRequest(
                            member.Id, brand.Id, tpl?.Id, NameBox.Text.Trim(), targetAmt, level.Code, RemarkBox.Text.Trim(), op,
                            InitialProgress: Math.Max(0m, initProgress)));
                        ResultMessage = "升级计划已建立。";
                        break;
                    }
                    case MemberBenefitActionKind.RecordTargetContribution:
                    {
                        var delta = ParsePositive(PrimaryBox.Text, "本次累计金额");
                        var res = await _assetService.RecordTargetContributionAsync(new RecordTargetContributionRequest(
                            _targetRecordId, delta, SecondaryBox.Text.Trim(), RemarkBox.Text.Trim(), op));
                        ResultMessage = res.Upgraded
                            ? $"进度已录入（¥{res.CurrentAmount:0.00}/¥{res.TargetAmount:0.00}），已达标并自动晋升会员品牌等级！"
                            : $"进度已录入，当前累计 ¥{res.CurrentAmount:0.00} / ¥{res.TargetAmount:0.00}。";
                        break;
                    }
                }
            }

            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"办理失败：{ex.Message}";
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }

    private static SelectOption RequireOption(ComboBox combo, string msg) =>
        combo.SelectedItem as SelectOption ?? throw new BusinessException(BizErrorCode.ValidationFailed, msg);

    private static decimal ParsePositive(string raw, string label)
    {
        if (!decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"请输入大于 0 的{label}。");
        }
        return val;
    }

    private sealed record SelectOption(long Id, string Code, string DisplayText, object? Payload = null);
    private sealed record ProductItem(long Id, string Name, string Barcode, decimal SalePrice, decimal Stock)
    {
        public string DisplayText => $"{Name}（{Barcode} · ¥{SalePrice:0.00} · 库存 {Stock:0.##}）";
    }
}
