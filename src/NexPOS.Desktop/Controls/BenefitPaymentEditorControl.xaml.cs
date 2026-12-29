using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Pos;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 1:1 对齐 V1.0.14 BenefitPaymentEditor.vue 的组合支付编辑器（聚合扫码+渠道字典 / 现金 / 会员余额）。
/// 修改现金或余额时自动将剩余差额分配给聚合扫码。
/// </summary>
public partial class BenefitPaymentEditorControl : UserControl
{
    private decimal _requiredAmount;
    private decimal? _memberBalance;
    private string _selectedPayTag = "NONGXIN";
    private bool _ready;
    private bool _suppressEvents;

    public event Action? PaymentsChanged;

    public BenefitPaymentEditorControl()
    {
        InitializeComponent();
        _ready = true;
    }

    public decimal RequiredAmount => _requiredAmount;
    public decimal TotalPaid => PosMath.RoundHalfUp(Parse(AggregateBox.Text) + Parse(CashBox.Text) + (BalanceBox.IsEnabled ? Parse(BalanceBox.Text) : 0m));
    public decimal UnpaidAmount => Math.Max(0m, PosMath.RoundHalfUp(_requiredAmount - TotalPaid));

    public void Configure(decimal requiredAmount, decimal? memberBalance, IReadOnlyList<(string Code, string Name)>? paySubTags)
    {
        _requiredAmount = Math.Max(0m, PosMath.RoundHalfUp(requiredAmount));
        _memberBalance = memberBalance;

        var tags = paySubTags is { Count: > 0 }
            ? paySubTags
            : [("NONGXIN", "农信扫码"), ("WECHAT", "微信支付"), ("ALIPAY", "支付宝"), ("ABC", "农行扫码"), ("WEIDIAN", "微店支付")];
        _selectedPayTag = tags[0].Code;
        BuildTagButtons(tags);

        if (memberBalance.HasValue)
        {
            BalanceRow.Visibility = Visibility.Visible;
            BalanceHintText.Text = $"可用 ¥{memberBalance.Value:N2}";
            BalanceBox.IsEnabled = memberBalance.Value > 0m;
        }
        else
        {
            BalanceRow.Visibility = Visibility.Collapsed;
            BalanceBox.IsEnabled = false;
        }

        SetRequiredAmount(_requiredAmount);
    }

    public void SetRequiredAmount(decimal requiredAmount)
    {
        _requiredAmount = Math.Max(0m, PosMath.RoundHalfUp(requiredAmount));
        _suppressEvents = true;
        try
        {
            CashBox.Text = "0.00";
            BalanceBox.Text = "0.00";
            AggregateBox.Text = _requiredAmount.ToString("0.00", CultureInfo.InvariantCulture);
        }
        finally
        {
            _suppressEvents = false;
        }
        RefreshSummary();
    }

    public List<PaymentRequest> BuildPayments()
    {
        var list = new List<PaymentRequest>();
        var agg = Parse(AggregateBox.Text);
        var cash = Parse(CashBox.Text);
        var bal = BalanceBox.IsEnabled ? Parse(BalanceBox.Text) : 0m;

        if (agg > 0m) list.Add(new PaymentRequest(PaymentMethod.Aggregate, _selectedPayTag, agg));
        if (cash > 0m) list.Add(new PaymentRequest(PaymentMethod.Cash, null, cash));
        if (bal > 0m) list.Add(new PaymentRequest(PaymentMethod.Balance, null, bal));

        if (list.Count == 0 && _requiredAmount == 0m)
        {
            list.Add(new PaymentRequest(PaymentMethod.Cash, null, 0m));
        }
        return list;
    }

    private void BuildTagButtons(IReadOnlyList<(string Code, string Name)> tags)
    {
        PayTagPanel.Children.Clear();
        foreach (var (code, name) in tags)
        {
            var btn = new Button
            {
                Content = name,
                Tag = code,
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 5, 4),
                FontSize = 11,
                Cursor = Cursors.Hand
            };
            btn.Click += (_, _) =>
            {
                _selectedPayTag = code;
                RefreshTagStyles();
                PaymentsChanged?.Invoke();
            };
            PayTagPanel.Children.Add(btn);
        }
        RefreshTagStyles();
    }

    private void RefreshTagStyles()
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(79, 70, 229));
        activeBg.Freeze();
        var normalBg = Brushes.White;
        var borderBrush = (Brush)FindResource("BorderLightBrush");
        var normalFg = (Brush)FindResource("TextSecondaryBrush");

        foreach (var btn in PayTagPanel.Children.OfType<Button>())
        {
            var selected = string.Equals(btn.Tag?.ToString(), _selectedPayTag, StringComparison.OrdinalIgnoreCase);
            btn.Background = selected ? activeBg : normalBg;
            btn.Foreground = selected ? Brushes.White : normalFg;
            btn.BorderBrush = selected ? activeBg : borderBrush;
            btn.BorderThickness = new Thickness(1);
        }
    }

    private void OnAmountTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppressEvents) return;

        if (ReferenceEquals(sender, CashBox) || ReferenceEquals(sender, BalanceBox))
        {
            _suppressEvents = true;
            try
            {
                var cash = Parse(CashBox.Text);
                var bal = BalanceBox.IsEnabled ? Parse(BalanceBox.Text) : 0m;
                if (ReferenceEquals(sender, BalanceBox) && _memberBalance.HasValue && bal > _memberBalance.Value)
                {
                    bal = _memberBalance.Value;
                    BalanceBox.Text = bal.ToString("0.00", CultureInfo.InvariantCulture);
                    BalanceBox.CaretIndex = BalanceBox.Text.Length;
                }

                var remain = Math.Max(0m, PosMath.RoundHalfUp(_requiredAmount - cash - bal));
                AggregateBox.Text = remain.ToString("0.00", CultureInfo.InvariantCulture);
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (!_ready) return;
        var cash = Parse(CashBox.Text);
        var bal = BalanceBox.IsEnabled ? Parse(BalanceBox.Text) : 0m;
        var agg = Parse(AggregateBox.Text);
        var total = PosMath.RoundHalfUp(cash + bal + agg);
        var nonCash = PosMath.RoundHalfUp(bal + agg);
        var unpaid = Math.Max(0m, PosMath.RoundHalfUp(_requiredAmount - total));
        var change = Math.Max(0m, PosMath.RoundHalfUp(cash - Math.Max(0m, _requiredAmount - nonCash)));

        HeaderAmountText.Text = $"应收 ¥{_requiredAmount:N2} / 实收 ¥{total:N2}";
        var danger = (Brush)FindResource("DangerBrush");
        var success = (Brush)FindResource("SuccessBrush");

        if (unpaid > 0m)
        {
            HeaderAmountText.Foreground = danger;
            StatusHintText.Foreground = danger;
            StatusHintText.Text = $"还差 ¥{unpaid:N2}";
        }
        else if (nonCash > _requiredAmount)
        {
            HeaderAmountText.Foreground = danger;
            StatusHintText.Foreground = danger;
            StatusHintText.Text = "非现金支付不得超额溢付";
        }
        else if (change > 0m)
        {
            HeaderAmountText.Foreground = success;
            StatusHintText.Foreground = success;
            StatusHintText.Text = $"现金找零 ¥{change:N2}";
        }
        else
        {
            HeaderAmountText.Foreground = success;
            StatusHintText.Foreground = success;
            StatusHintText.Text = "支付金额已匹配";
        }

        PaymentsChanged?.Invoke();
    }

    private void OnBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    private static decimal Parse(string? raw)
        => decimal.TryParse((raw ?? string.Empty).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0m
            ? PosMath.RoundHalfUp(v)
            : 0m;
}
