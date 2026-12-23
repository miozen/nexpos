using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Pos;
using NexPOS.Domain.Pos;

namespace NexPOS.Desktop.Pos;

public sealed class CheckoutDialogResult
{
    public required IReadOnlyList<PaymentRequest> Payments { get; init; }
    public decimal ManualDeduct { get; init; }
    public string? RefundReason { get; init; }
}

public partial class CheckoutDialog : Window
{
    private sealed record PayMethodOption(string Code, string Name);

    private sealed class PayRow : INotifyPropertyChanged
    {
        private string _methodCode = PaymentMethod.Cash;
        private string _payTag = string.Empty;
        private string _amountText = string.Empty;

        public string MethodCode
        {
            get => _methodCode;
            set { _methodCode = value; OnPropertyChanged(); }
        }

        public string PayTag
        {
            get => _payTag;
            set { _payTag = value; OnPropertyChanged(); }
        }

        public string AmountText
        {
            get => _amountText;
            set { _amountText = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name ?? string.Empty));
    }

    private readonly decimal _baseFinalPay;
    private decimal _finalPay;
    private readonly long _memberId;
    private readonly ObservableCollection<PayRow> _rows = [];
    private bool _ready;

    public CheckoutDialogResult? Result { get; private set; }
    public string FinalPayText => $"¥{_finalPay:N2}";

    public CheckoutDialog(decimal finalPay, long memberId)
    {
        _baseFinalPay = finalPay;
        _finalPay = finalPay;
        _memberId = memberId;

        InitializeComponent();
        DataContext = this;

        var methods = new[]
        {
            new PayMethodOption(PaymentMethod.Aggregate, "聚合扫码"),
            new PayMethodOption(PaymentMethod.Cash, "现金"),
            new PayMethodOption(PaymentMethod.Balance, "会员余额")
        };
        foreach (var column in PayGrid.Columns.OfType<DataGridComboBoxColumn>())
        {
            column.ItemsSource = methods;
        }

        AddPayRow(new PayRow
        {
            MethodCode = PaymentMethod.Aggregate,
            PayTag = "WECHAT",
            AmountText = _finalPay.ToString("0.00")
        });

        PayGrid.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => Recalculate();
        _ready = true;
        Recalculate();
    }

    private void AddPayRow(PayRow row)
    {
        row.PropertyChanged += (_, _) => Recalculate();
        _rows.Add(row);
    }

    private void OnAddPayment(object sender, RoutedEventArgs e)
    {
        var currentPaid = _rows.Sum(x => decimal.TryParse(x.AmountText, out var v) ? v : 0m);
        var remain = Math.Max(0m, _finalPay - currentPaid);
        AddPayRow(new PayRow
        {
            MethodCode = PaymentMethod.Cash,
            AmountText = remain > 0m ? remain.ToString("0.00") : string.Empty
        });
        Recalculate();
    }

    private void OnManualDeductChanged(object sender, TextChangedEventArgs e)
    {
        // 防御 XAML 初始化阶段控件尚未全部构造完毕导致的 NullReferenceException
        if (!_ready || ManualDeductBox is null || FinalPayValueText is null)
        {
            return;
        }

        var value = decimal.TryParse(ManualDeductBox.Text, out var parsed) ? parsed : 0m;
        value = Math.Clamp(value, 0m, _baseFinalPay);
        _finalPay = _baseFinalPay - value;
        FinalPayValueText.Text = $"¥{_finalPay:N2}";
        if (_rows.Count == 1)
        {
            _rows[0].AmountText = _finalPay.ToString("0.00");
        }

        Recalculate();
    }

    private void Recalculate()
    {
        if (!_ready || TotalPaidText is null || ChangeText is null)
        {
            return;
        }

        var total = _rows.Sum(x => decimal.TryParse(x.AmountText, out var v) ? v : 0m);
        TotalPaidText.Text = $"¥{total:N2}";
        var change = Math.Max(0m, total - _finalPay);
        ChangeText.Text = $"¥{change:N2}";
        if (ErrorText is not null)
        {
            ErrorText.Text = string.Empty;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        var payments = new List<PaymentRequest>();
        foreach (var row in _rows)
        {
            if (!decimal.TryParse(row.AmountText, out var amount) || amount <= 0m)
            {
                continue;
            }

            if (string.Equals(row.MethodCode, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase) && _memberId <= 0)
            {
                ErrorText.Text = "未绑定会员，不能使用会员余额支付。";
                return;
            }

            payments.Add(new PaymentRequest(
                row.MethodCode,
                string.IsNullOrWhiteSpace(row.PayTag) ? null : row.PayTag.Trim().ToUpperInvariant(),
                amount));
        }

        if (payments.Count == 0)
        {
            ErrorText.Text = "请至少填写一条大于 0 的支付金额。";
            return;
        }

        var totalPaid = payments.Sum(p => p.Amount);
        if (totalPaid < _finalPay)
        {
            ErrorText.Text = $"实收金额不足，还差 ¥{(_finalPay - totalPaid):N2}。";
            return;
        }

        Result = new CheckoutDialogResult
        {
            Payments = payments,
            ManualDeduct = _baseFinalPay - _finalPay,
            RefundReason = null
        };
        DialogResult = true;
        Close();
    }
}
