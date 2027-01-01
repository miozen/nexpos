using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

public sealed class CheckoutDialogResult
{
    public required IReadOnlyList<PaymentRequest> Payments { get; init; }
    public decimal ManualDeduct { get; init; }
    public bool WaiveCoupon { get; init; }
    public int VoucherCount { get; init; }
    public VoucherRuleRequest? VoucherRule { get; init; }
    public bool IncludeTargetPlan { get; init; } = true;
    public IReadOnlyList<long> SelectedTargetPlanIds { get; init; } = [];
    public string? RefundReason { get; init; }
}

public sealed record CheckoutCartBrandLine(
    long? BrandId,
    decimal SubTotalMember,
    decimal SubTotalCoupon);

public sealed record CheckoutDialogContext(
    decimal BaseFinalPay,
    decimal CouponDeduct,
    decimal ParticipatingAmount,
    decimal TotalQuantity,
    long MemberId,
    string? MemberName,
    string? MemberPhone,
    decimal MemberBalance,
    decimal MemberCoupon,
    int MemberVoucherCount,
    IReadOnlyList<MemberAvailableCouponDto> AvailableCoupons,
    IReadOnlyList<(string Code, string Name)> PaySubTags,
    IReadOnlyList<CheckoutTargetPlanOptionDto>? TargetPlanOptions = null,
    IReadOnlyList<CheckoutCartBrandLine>? CartBrandLines = null,
    string? WindowTitle = null,
    string? TopNoticeText = null,
    bool HideTargetPlanSection = false,
    string? ConfirmButtonText = null,
    bool HideVoucherSection = false,
    bool HideManualDiscount = false);

public partial class CheckoutDialog : Window
{
    private sealed record VoucherOption(string Display, int MaxUsable, VoucherRuleRequest? Rule, decimal DiscountAmount);
    private sealed class TargetPlanRowItem
    {
        public required CheckoutTargetPlanOptionDto Plan { get; init; }
        public required CheckBox CheckBox { get; init; }
        public required TextBlock ContributionText { get; init; }
    }

    private readonly CheckoutDialogContext _ctx;
    private readonly List<TargetPlanRowItem> _targetPlanRows = [];
    private decimal _currentFinalPay;
    private string _selectedPayTag = "NONGXIN";
    private int _usedVoucherCount;
    private bool _ready;
    private bool _suppressPaymentEvent;
    private bool _suppressTargetPlanCheck;

    public CheckoutDialogResult? Result { get; private set; }
    public string FinalPayText => $"¥{_currentFinalPay:N2}";

    /// <summary>向后兼容的简化构造（供自动化 STA 测试调用）。</summary>
    public CheckoutDialog(decimal finalPay, long memberId)
        : this(new CheckoutDialogContext(
            finalPay, 0m, finalPay, 1m, memberId, null, null, 0m, 0m, 0,
            [],
            [("NONGXIN", "农信扫码"), ("WECHAT", "微信支付"), ("ALIPAY", "支付宝"), ("ABC", "农行扫码"), ("WEIDIAN", "微店支付")]))
    {
    }

    public CheckoutDialog(CheckoutDialogContext ctx)
    {
        _ctx = ctx;
        _currentFinalPay = Math.Max(0m, ctx.BaseFinalPay);

        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(ctx.WindowTitle))
        {
            Title = ctx.WindowTitle;
        }
        if (!string.IsNullOrWhiteSpace(ctx.TopNoticeText))
        {
            TopNoticeTextBlock.Text = ctx.TopNoticeText;
            TopNoticeBanner.Visibility = Visibility.Visible;
        }
        if (!string.IsNullOrWhiteSpace(ctx.ConfirmButtonText))
        {
            ConfirmButton.Content = ctx.ConfirmButtonText;
        }
        if (ctx.HideTargetPlanSection)
        {
            TargetPlanSection.Visibility = Visibility.Collapsed;
        }
        if (ctx.HideVoucherSection)
        {
            VoucherSection.Visibility = Visibility.Collapsed;
        }
        if (ctx.HideVoucherSection && ctx.HideTargetPlanSection)
        {
            LeftPromoCard.Visibility = Visibility.Collapsed;
        }
        if (ctx.HideManualDiscount)
        {
            ManualDeductRow.Visibility = Visibility.Collapsed;
            if (ctx.CouponDeduct <= 0m)
            {
                WaiveCouponRow.Visibility = Visibility.Collapsed;
            }
        }

        // 1. 左侧会员资产卡
        if (ctx.MemberId > 0 && !string.IsNullOrWhiteSpace(ctx.MemberName))
        {
            GuestCardPanel.Visibility = Visibility.Collapsed;
            MemberCardPanel.Visibility = Visibility.Visible;
            MemberAvatarText.Text = ctx.MemberName.Trim()[..1];
            MemberNameText.Text = ctx.MemberName;
            MemberPhoneText.Text = ctx.MemberPhone ?? string.Empty;
            MemberBalanceText.Text = $"¥{ctx.MemberBalance:N2}";
            MemberCouponText.Text = $"¥{ctx.MemberCoupon:N2}";
            MemberVoucherCountText.Text = $"{ctx.MemberVoucherCount} 张";
            BalancePayBox.IsEnabled = ctx.MemberBalance > 0m;
        }
        else
        {
            GuestCardPanel.Visibility = Visibility.Visible;
            MemberCardPanel.Visibility = Visibility.Collapsed;
            BalancePayBox.IsEnabled = false;
        }

        // 2. 满减券下拉选择器
        ParticipatingText.Text = $"当前符合活动金额：¥{ctx.ParticipatingAmount:N2}";
        var voucherOptions = new List<VoucherOption> { new("不使用满减券", 0, null, 0m) };
        foreach (var c in ctx.AvailableCoupons)
        {
            var canUse = ctx.ParticipatingAmount >= c.ThresholdAmount && c.ThresholdAmount > 0m;
            if (!canUse) continue;
            var maxUsable = Math.Min(c.OwnedCount, (int)Math.Floor(ctx.ParticipatingAmount / c.ThresholdAmount));
            if (maxUsable <= 0) continue;
            var label = $"{c.Name}（满{c.ThresholdAmount:0.##}减{c.DiscountAmount:0.##}，可用{c.OwnedCount}张）";
            // DEF-025: 传递选定满减券规则 RuleId 供后端查库权威校验并精准核销
            voucherOptions.Add(new VoucherOption(label, maxUsable, new VoucherRuleRequest(c.ThresholdAmount, c.DiscountAmount, c.RuleId), c.DiscountAmount));
        }
        VoucherCombo.ItemsSource = voucherOptions;
        VoucherCombo.SelectedIndex = 0;
        VoucherCombo.IsEnabled = voucherOptions.Count > 1;

        // 3. 会员升级计划列表（1:1 对齐 V1.0.14 CheckoutModal.vue：匹配同品牌进行中计划、默认勾选、可逐条关闭、按明细实时计算本单计入额）
        BuildTargetPlanOptions(ctx.HideTargetPlanSection || ctx.MemberId <= 0 ? [] : (ctx.TargetPlanOptions ?? []));

        // 4. 动态聚合扫码子标签按钮（来源 sys_dict_detail paySubTag）
        var tags = ctx.PaySubTags.Count > 0
            ? ctx.PaySubTags
            : [("NONGXIN", "农信扫码"), ("WECHAT", "微信支付"), ("ALIPAY", "支付宝"), ("ABC", "农行扫码"), ("WEIDIAN", "微店支付")];
        _selectedPayTag = tags[0].Code;
        BuildPayTagButtons(tags);

        // 5. 初始化金额与件数
        TotalQtyText.Text = $"共 {ctx.TotalQuantity:0.###} 件";
        WaiveCouponCheck.IsEnabled = ctx.CouponDeduct > 0m;

        _ready = true;
        RecalculateReceivable(autoFillAggregate: true);
    }

    private void BuildPayTagButtons(IReadOnlyList<(string Code, string Name)> tags)
    {
        PayTagPanel.Children.Clear();
        var chipStyle = (Style)FindResource("PayTagChipButton");
        foreach (var (code, name) in tags)
        {
            var btn = new Button
            {
                Content = name,
                Tag = code,
                Style = chipStyle
            };
            btn.Click += OnPayTagClick;
            PayTagPanel.Children.Add(btn);
        }
        UpdatePayTagButtonStyles();
    }

    private void UpdatePayTagButtonStyles()
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(34, 197, 94));
        var activeFg = Brushes.White;
        var normalBg = Brushes.White;
        var normalFg = (Brush)FindResource("TextSecondaryBrush");
        var normalBorder = (Brush)FindResource("BorderLightBrush");

        foreach (var child in PayTagPanel.Children.OfType<Button>())
        {
            var isSelected = string.Equals(child.Tag?.ToString(), _selectedPayTag, StringComparison.OrdinalIgnoreCase);
            child.Background = isSelected ? activeBg : normalBg;
            child.Foreground = isSelected ? activeFg : normalFg;
            child.BorderBrush = isSelected ? activeBg : normalBorder;
            child.BorderThickness = new Thickness(1);
            child.FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal;
        }
    }

    private void OnPayTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string code })
        {
            _selectedPayTag = code;
            UpdatePayTagButtonStyles();
        }
    }

    private void BuildTargetPlanOptions(IReadOnlyList<CheckoutTargetPlanOptionDto> options)
    {
        TargetPlansPanel.Children.Clear();
        _targetPlanRows.Clear();

        if (options.Count == 0)
        {
            TargetPlansScroll.Visibility = Visibility.Collapsed;
            TargetPlanHintText.Visibility = Visibility.Visible;
            TargetPlanHintText.Text = _ctx.MemberId > 0
                ? "本单没有可计入的升级计划；其他品牌商品不计入计划。"
                : "散客消费不计入会员升级计划。";
            return;
        }

        TargetPlansScroll.Visibility = Visibility.Visible;
        TargetPlanHintText.Visibility = Visibility.Collapsed;

        var checkedBrands = new HashSet<long>();
        var rowBg = new SolidColorBrush(Color.FromRgb(238, 242, 255));
        rowBg.Freeze();
        var subFg = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        subFg.Freeze();

        foreach (var plan in options)
        {
            // 同品牌默认只勾选第一个进行中计划，避免违反「同一品牌最多确认一个计划」后端守卫
            var defaultChecked = checkedBrands.Add(plan.BrandId);
            var cb = new CheckBox
            {
                Content = "计入",
                IsChecked = defaultChecked,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = plan
            };
            cb.Checked += OnTargetPlanChecked;

            var nameText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(plan.TargetTierName) ? "升级计划" : plan.TargetTierName,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };

            var contribText = new TextBlock
            {
                FontSize = 11,
                Foreground = subFg,
                VerticalAlignment = VerticalAlignment.Center
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(cb, 0);
            Grid.SetColumn(nameText, 1);
            Grid.SetColumn(contribText, 2);
            grid.Children.Add(cb);
            grid.Children.Add(nameText);
            grid.Children.Add(contribText);

            var border = new Border
            {
                Background = rowBg,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 5),
                ToolTip = $"{plan.BrandName} · {plan.TargetTierName}（当前 ¥{plan.CurrentAmount:N2} / 目标 ¥{plan.TargetAmount:N2} → {plan.UpgradeLevelName}）",
                Child = grid
            };

            TargetPlansPanel.Children.Add(border);
            _targetPlanRows.Add(new TargetPlanRowItem
            {
                Plan = plan,
                CheckBox = cb,
                ContributionText = contribText
            });
        }

        RefreshTargetPlanContributions();
    }

    private void OnTargetPlanChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressTargetPlanCheck || sender is not CheckBox { Tag: CheckoutTargetPlanOptionDto checkedPlan })
        {
            return;
        }

        // 同品牌互斥：同一品牌只能确认一个升级计划计入本单
        _suppressTargetPlanCheck = true;
        try
        {
            foreach (var row in _targetPlanRows)
            {
                if (row.Plan.BrandId == checkedPlan.BrandId && row.Plan.PlanId != checkedPlan.PlanId && row.CheckBox.IsChecked == true)
                {
                    row.CheckBox.IsChecked = false;
                }
            }
        }
        finally
        {
            _suppressTargetPlanCheck = false;
        }
    }

    private void RefreshTargetPlanContributions()
    {
        if (_targetPlanRows.Count == 0) return;
        var lines = _ctx.CartBrandLines ?? [];

        foreach (var row in _targetPlanRows)
        {
            decimal brandSum = 0m;
            foreach (var line in lines)
            {
                if (line.BrandId != row.Plan.BrandId) continue;
                // L-06 (STAB-13): SubTotalMember 已是核券后的会员实付小计，严禁再减 SubTotalCoupon
                var net = Math.Max(0m, PosMath.RoundHalfUp(line.SubTotalMember));
                brandSum = PosMath.RoundHalfUp(brandSum + net);
            }

            row.ContributionText.Text = $"本单计入¥{brandSum:N2}";
        }
    }

    private void RecalculateReceivable(bool autoFillAggregate)
    {
        if (!_ready) return;

        var voucherOpt = VoucherCombo.SelectedItem as VoucherOption;
        var voucherDeduct = voucherOpt is { MaxUsable: > 0 } ? PosMath.RoundHalfUp(voucherOpt.DiscountAmount * _usedVoucherCount) : 0m;
        var manualDeduct = ParseAmount(ManualDeductBox.Text);
        var waiveCoupon = WaiveCouponCheck.IsChecked == true;

        var afterVoucher = Math.Max(0m, PosMath.RoundHalfUp(_ctx.BaseFinalPay - voucherDeduct));
        manualDeduct = Math.Clamp(manualDeduct, 0m, afterVoucher);
        _currentFinalPay = Math.Max(0m, PosMath.RoundHalfUp(afterVoucher - manualDeduct));

        FinalPayValueText.Text = $"¥{_currentFinalPay:N2}";
        if (_ctx.CouponDeduct > 0m)
        {
            CouponDeductHintText.Visibility = Visibility.Visible;
            CouponDeductHintText.Text = waiveCoupon
                ? $"（免扣会员券：¥{_ctx.CouponDeduct:N2}）"
                : $"（抵扣会员券：¥{_ctx.CouponDeduct:N2}）";
        }
        else
        {
            CouponDeductHintText.Visibility = Visibility.Collapsed;
        }

        var couponInsufficient = !waiveCoupon && _ctx.MemberId > 0 && _ctx.CouponDeduct > 0m && _ctx.MemberCoupon < _ctx.CouponDeduct;
        CouponInsufficientText.Visibility = couponInsufficient ? Visibility.Visible : Visibility.Collapsed;
        if (couponInsufficient)
        {
            CouponInsufficientText.Text = $"会员券余额不足以抵扣 ¥{_ctx.CouponDeduct:N2}，请先充值或勾选免收会员券";
        }

        if (autoFillAggregate)
        {
            _suppressPaymentEvent = true;
            var cash = ParseAmount(CashPayBox.Text);
            var bal = BalancePayBox.IsEnabled ? Math.Min(ParseAmount(BalancePayBox.Text), _ctx.MemberBalance) : 0m;
            var remain = Math.Max(0m, PosMath.RoundHalfUp(_currentFinalPay - cash - bal));
            AggregatePayBox.Text = remain.ToString("0.00", CultureInfo.InvariantCulture);
            _suppressPaymentEvent = false;
        }

        UpdatePaymentSummary();
    }

    private void UpdatePaymentSummary()
    {
        if (!_ready) return;
        var cash = ParseAmount(CashPayBox.Text);
        var bal = BalancePayBox.IsEnabled ? ParseAmount(BalancePayBox.Text) : 0m;
        var agg = ParseAmount(AggregatePayBox.Text);
        var totalPaid = PosMath.RoundHalfUp(cash + bal + agg);
        TotalPaidText.Text = $"¥{totalPaid:N2}";

        var waiveCoupon = WaiveCouponCheck.IsChecked == true;
        var couponInsufficient = !waiveCoupon && _ctx.MemberId > 0 && _ctx.CouponDeduct > 0m && _ctx.MemberCoupon < _ctx.CouponDeduct;

        var diff = PosMath.RoundHalfUp(totalPaid - _currentFinalPay);
        if (diff < 0m)
        {
            ChangeOrDiffText.Text = $"还差：¥{Math.Abs(diff):N2}";
            ChangeOrDiffText.Foreground = (Brush)FindResource("DangerBrush");
            ConfirmButton.IsEnabled = false;
        }
        else if (diff > 0m)
        {
            if (cash < diff)
            {
                ChangeOrDiffText.Text = "非现金支付不得超额溢付";
                ChangeOrDiffText.Foreground = (Brush)FindResource("DangerBrush");
                ConfirmButton.IsEnabled = false;
            }
            else
            {
                ChangeOrDiffText.Text = $"现金找零：¥{diff:N2}";
                ChangeOrDiffText.Foreground = (Brush)FindResource("SuccessBrush");
                ConfirmButton.IsEnabled = !couponInsufficient;
            }
        }
        else
        {
            ChangeOrDiffText.Text = "金额已足额匹配";
            ChangeOrDiffText.Foreground = (Brush)FindResource("SuccessBrush");
            ConfirmButton.IsEnabled = !couponInsufficient;
        }
    }

    private void OnVoucherSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (VoucherCombo.SelectedItem is VoucherOption { MaxUsable: > 0 } opt)
        {
            _usedVoucherCount = opt.MaxUsable;
            VoucherMaxText.Text = $"最多可用 {opt.MaxUsable} 张";
            VoucherUseCountText.Text = _usedVoucherCount.ToString(CultureInfo.InvariantCulture);
            VoucherCountPanel.Visibility = Visibility.Visible;
        }
        else
        {
            _usedVoucherCount = 0;
            VoucherCountPanel.Visibility = Visibility.Collapsed;
        }
        RecalculateReceivable(autoFillAggregate: true);
    }

    private void OnVoucherCountMinus(object sender, RoutedEventArgs e)
    {
        if (_usedVoucherCount <= 1) return;
        _usedVoucherCount--;
        VoucherUseCountText.Text = _usedVoucherCount.ToString(CultureInfo.InvariantCulture);
        RecalculateReceivable(autoFillAggregate: true);
    }

    private void OnVoucherCountPlus(object sender, RoutedEventArgs e)
    {
        if (VoucherCombo.SelectedItem is not VoucherOption opt || _usedVoucherCount >= opt.MaxUsable) return;
        _usedVoucherCount++;
        VoucherUseCountText.Text = _usedVoucherCount.ToString(CultureInfo.InvariantCulture);
        RecalculateReceivable(autoFillAggregate: true);
    }

    private void OnManualDeductChanged(object sender, TextChangedEventArgs e)
    {
        if (_ready) RecalculateReceivable(autoFillAggregate: true);
    }

    private void OnManualMinusClick(object sender, RoutedEventArgs e)
    {
        var cur = Math.Max(0m, ParseAmount(ManualDeductBox.Text) - 1m);
        ManualDeductBox.Text = cur.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void OnManualPlusClick(object sender, RoutedEventArgs e)
    {
        var voucherOpt = VoucherCombo.SelectedItem as VoucherOption;
        var voucherDeduct = voucherOpt is { MaxUsable: > 0 } ? PosMath.RoundHalfUp(voucherOpt.DiscountAmount * _usedVoucherCount) : 0m;
        var afterVoucher = Math.Max(0m, PosMath.RoundHalfUp(_ctx.BaseFinalPay - voucherDeduct));
        var cur = Math.Min(afterVoucher, ParseAmount(ManualDeductBox.Text) + 1m);
        ManualDeductBox.Text = cur.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void OnWaiveCouponChanged(object sender, RoutedEventArgs e)
    {
        if (_ready)
        {
            RefreshTargetPlanContributions();
            RecalculateReceivable(autoFillAggregate: false);
        }
    }

    private void OnPaymentBoxChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppressPaymentEvent) return;

        // 1:1 复刻原版 CheckoutModal.handlePaymentChange：
        // 修改现金或会员余额时，自动将剩余差额分配落到聚合扫码；余额超限时自动回弹为最大可用余额。
        if (ReferenceEquals(sender, CashPayBox) || ReferenceEquals(sender, BalancePayBox))
        {
            _suppressPaymentEvent = true;
            try
            {
                var cash = ParseAmount(CashPayBox.Text);
                var bal = BalancePayBox.IsEnabled ? ParseAmount(BalancePayBox.Text) : 0m;
                if (ReferenceEquals(sender, BalancePayBox) && bal > _ctx.MemberBalance)
                {
                    bal = _ctx.MemberBalance;
                    BalancePayBox.Text = bal.ToString("0.00", CultureInfo.InvariantCulture);
                    BalancePayBox.CaretIndex = BalancePayBox.Text.Length;
                }

                var remain = Math.Max(0m, PosMath.RoundHalfUp(_currentFinalPay - cash - bal));
                AggregatePayBox.Text = remain.ToString("0.00", CultureInfo.InvariantCulture);
            }
            finally
            {
                _suppressPaymentEvent = false;
            }
        }

        UpdatePaymentSummary();
    }

    private void OnAmountBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (ConfirmButton.IsEnabled) OnConfirm(this, new RoutedEventArgs());
        }
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        var cash = ParseAmount(CashPayBox.Text);
        var bal = BalancePayBox.IsEnabled ? ParseAmount(BalancePayBox.Text) : 0m;
        var agg = ParseAmount(AggregatePayBox.Text);

        if (bal > _ctx.MemberBalance)
        {
            MessageBox.Show($"会员余额支付不能超过可用余额（¥{_ctx.MemberBalance:N2}）。", "混合收银工作站", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var payments = new List<PaymentRequest>();
        if (cash > 0m) payments.Add(new PaymentRequest(PaymentMethod.Cash, null, cash));
        if (bal > 0m) payments.Add(new PaymentRequest(PaymentMethod.Balance, null, bal));
        if (agg > 0m) payments.Add(new PaymentRequest(PaymentMethod.Aggregate, _selectedPayTag, agg));

        if (payments.Count == 0 && _currentFinalPay == 0m)
        {
            payments.Add(new PaymentRequest(PaymentMethod.Cash, null, 0m));
        }

        if (payments.Count == 0)
        {
            MessageBox.Show("请至少录入一种有效支付方式。", "混合收银工作站", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var voucherOpt = VoucherCombo.SelectedItem as VoucherOption;
        var voucherDeduct = voucherOpt is { MaxUsable: > 0 } ? PosMath.RoundHalfUp(voucherOpt.DiscountAmount * _usedVoucherCount) : 0m;
        var afterVoucher = Math.Max(0m, PosMath.RoundHalfUp(_ctx.BaseFinalPay - voucherDeduct));
        var manual = Math.Clamp(ParseAmount(ManualDeductBox.Text), 0m, afterVoucher);

        var selectedPlanIds = _targetPlanRows
            .Where(r => r.CheckBox.IsChecked == true)
            .Select(r => r.Plan.PlanId)
            .ToList();

        Result = new CheckoutDialogResult
        {
            Payments = payments,
            ManualDeduct = manual,
            WaiveCoupon = WaiveCouponCheck.IsChecked == true,
            VoucherCount = voucherOpt is { MaxUsable: > 0 } ? _usedVoucherCount : 0,
            VoucherRule = voucherOpt?.Rule,
            IncludeTargetPlan = selectedPlanIds.Count > 0,
            SelectedTargetPlanIds = selectedPlanIds
        };
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private static decimal ParseAmount(string? text)
        => decimal.TryParse((text ?? string.Empty).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0m
            ? PosMath.RoundHalfUp(v)
            : 0m;
}
