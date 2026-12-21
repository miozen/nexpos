using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using WanxiangPOS.Application.Pos;
using WanxiangPOS.Domain.Pos;

namespace WanxiangPOS.Desktop.Pos;

public sealed class CheckoutDialogResult
{
    public required IReadOnlyList<PaymentRequest> Payments { get; init; }
    public decimal ManualDeduct { get; init; }
    public string? RefundReason { get; init; }
}

public partial class CheckoutDialog : Window
{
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
    public CheckoutDialogResult? Result { get; private set; }
    public string FinalPayText => $"¥{_finalPay:N2}";

    public CheckoutDialog(decimal finalPay, long memberId)
    {
        InitializeComponent();
        _baseFinalPay = finalPay;
        _finalPay = finalPay;
        _memberId = memberId;
        DataContext = this;

        // 设置支付方式下拉（DataGridComboBoxColumn 的 ItemsSource）
        foreach (var column in PayGrid.Columns.OfType<DataGridComboBoxColumn>())
        {
            column.ItemsSource = new[] { PaymentMethod.Cash, PaymentMethod.Balance, PaymentMethod.Aggregate };
        }

        _rows.Add(new PayRow { MethodCode = PaymentMethod.Aggregate, PayTag = "WECHAT", AmountText = _finalPay.ToString("0.00") });
        PayGrid.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => Recalculate();
        Recalculate();
    }

    private void OnAddPayment(object sender, RoutedEventArgs e)
    {
        _rows.Add(new PayRow { MethodCode = PaymentMethod.Cash, AmountText = string.Empty });
        Recalculate();
    }

    private void OnManualDeductChanged(object sender, TextChangedEventArgs e)
    {
        var value = decimal.TryParse(ManualDeductBox.Text, out var parsed) ? parsed : 0m;
        value = Math.Clamp(value, 0m, _baseFinalPay);
        _finalPay = _baseFinalPay - value;
        FinalPayValueText.Text = $"¥{_finalPay:N2}";
        Recalculate();
    }

    private void Recalculate()
    {
        var total = _rows.Sum(x => decimal.TryParse(x.AmountText, out var v) ? v : 0m);
        TotalPaidText.Text = $"¥{total:N2}";
        var change = Math.Max(0m, total - _finalPay);
        ChangeText.Text = $"¥{change:N2}";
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

            payments.Add(new PaymentRequest(
                row.MethodCode,
                string.IsNullOrWhiteSpace(row.PayTag) ? null : row.PayTag.Trim().ToUpperInvariant(),
                amount));
        }

        if (payments.Count == 0)
        {
            MessageBox.Show("请至少填写一条有效支付金额。", "收银台", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Result = new CheckoutDialogResult
        {
            Payments = payments,
            ManualDeduct = _baseFinalPay - _finalPay,
            RefundReason = string.IsNullOrWhiteSpace(RefundReasonBox.Text) ? null : RefundReasonBox.Text.Trim()
        };
        DialogResult = true;
        Close();
    }
}
