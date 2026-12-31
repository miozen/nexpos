using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class QuantityDepositConfirmWindow : Window
{
    private readonly Func<decimal, Task<TrialResult?>> _retrialFunc;
    private TrialResult _pricing;
    private decimal _manualDiscount;
    private bool _ready;

    public decimal ManualDiscount => _manualDiscount;
    public List<PaymentRequest> SelectedPayments { get; private set; } = [];

    public QuantityDepositConfirmWindow(
        TrialResult initialPricing,
        decimal memberBalance,
        IReadOnlyList<(string Code, string Name)> paySubTags,
        Func<decimal, Task<TrialResult?>> retrialFunc)
    {
        InitializeComponent();
        _pricing = initialPricing;
        _retrialFunc = retrialFunc;

        PaymentEditor.Configure(initialPricing.FinalPayAmount, memberBalance, paySubTags);
        PaymentEditor.PaymentsChanged += UpdateConfirmState;
        ApplyPricing(initialPricing);
        _ready = true;
    }

    private void ApplyPricing(TrialResult p)
    {
        _pricing = p;
        MemberAmountText.Text = $"¥{p.TotalMemberAmount:N2}";
        ManualDeductText.Text = $"¥{p.ManualDeduct:N2}";
        FinalPayText.Text = $"¥{p.FinalPayAmount:N2}";
        PrivilegeText.Text = $"¥{p.TotalPrivilegeAmount:N2}";
        PaymentEditor.SetRequiredAmount(p.FinalPayAmount);
        UpdateConfirmState();
    }

    private void UpdateConfirmState()
    {
        ConfirmButton.IsEnabled = PaymentEditor.UnpaidAmount <= 0m;
    }

    private int _retrialGeneration;

    private async void OnManualDiscountChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        decimal.TryParse(ManualDiscountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val);
        val = Math.Clamp(PosMath.RoundHalfUp(Math.Max(0m, val)), 0m, _pricing.TotalMemberAmount);
        _manualDiscount = val;
        var gen = ++_retrialGeneration;
        try
        {
            await Task.Delay(120);
            if (gen != _retrialGeneration) return;
            var next = await _retrialFunc(_manualDiscount);
            if (gen == _retrialGeneration && next is not null)
            {
                ApplyPricing(next);
            }
        }
        catch { }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (PaymentEditor.UnpaidAmount > 0m) return;
        SelectedPayments = PaymentEditor.BuildPayments();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
