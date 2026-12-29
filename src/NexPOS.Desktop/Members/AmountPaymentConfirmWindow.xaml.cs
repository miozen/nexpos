using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;

namespace NexPOS.Desktop.Members;

/// <summary>
/// 品牌权益包购买（选包+组合支付）与权益提货补差（组合支付）共用确认窗。
/// </summary>
public partial class AmountPaymentConfirmWindow : Window
{
    private sealed record PackageOption(BrandAmountPackageDto Package)
    {
        public string DisplayText => $"{Package.BrandName} / {Package.Name} / 售价 ¥{Package.SalePrice:N2} / 权益 ¥{Package.FaceAmount:N2}";
    }

    private readonly bool _isPurchaseMode;
    private readonly decimal? _memberBalance;
    private readonly IReadOnlyList<(string Code, string Name)> _paySubTags;

    public BrandAmountPackageDto? SelectedPackage => (PackageCombo.SelectedItem as PackageOption)?.Package;
    public List<PaymentRequest> SelectedPayments { get; private set; } = [];

    /// <summary>模式 A：购买品牌权益包。</summary>
    public AmountPaymentConfirmWindow(
        IReadOnlyList<BrandAmountPackageDto> enabledPackages,
        decimal memberBalance,
        IReadOnlyList<(string Code, string Name)> paySubTags)
    {
        InitializeComponent();
        _isPurchaseMode = true;
        _memberBalance = memberBalance;
        _paySubTags = paySubTags;

        Title = "购买品牌权益包";
        ConfirmButton.Content = "确认购买";
        PackagePickerPanel.Visibility = Visibility.Visible;
        PackageCombo.ItemsSource = enabledPackages.Select(p => new PackageOption(p)).ToList();

        PaymentEditor.Configure(0m, memberBalance, paySubTags);
        PaymentEditor.PaymentsChanged += UpdateConfirmState;
        if (enabledPackages.Count > 0)
        {
            PackageCombo.SelectedIndex = 0;
        }
        UpdateConfirmState();
    }

    /// <summary>模式 B：品牌权益提货补差确认。</summary>
    public AmountPaymentConfirmWindow(
        AmountPickupPreviewDto preview,
        decimal memberBalance,
        IReadOnlyList<(string Code, string Name)> paySubTags)
    {
        InitializeComponent();
        _isPurchaseMode = false;
        _memberBalance = memberBalance;
        _paySubTags = paySubTags;

        Title = "确认权益提货";
        ConfirmButton.Content = "确认提货";
        SummaryBanner.Visibility = Visibility.Visible;
        SummaryText.Text = $"商品金额 ¥{preview.GoodsAmount:N2} · 权益抵扣 ¥{preview.RightDeductAmount:N2} · 需补差 ¥{preview.SupplementAmount:N2} · 提货后余额 ¥{preview.RemainingAmountAfter:N2}";

        PaymentEditor.Configure(preview.SupplementAmount, memberBalance, paySubTags);
        PaymentEditor.Visibility = preview.SupplementAmount > 0m ? Visibility.Visible : Visibility.Collapsed;
        PaymentEditor.PaymentsChanged += UpdateConfirmState;
        UpdateConfirmState();
    }

    private void OnPackageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedPackage is { } pkg)
        {
            PaymentEditor.SetRequiredAmount(pkg.SalePrice);
        }
        else
        {
            PaymentEditor.SetRequiredAmount(0m);
        }
        UpdateConfirmState();
    }

    private void UpdateConfirmState()
    {
        if (_isPurchaseMode)
        {
            ConfirmButton.IsEnabled = SelectedPackage is not null && PaymentEditor.UnpaidAmount <= 0m;
        }
        else
        {
            ConfirmButton.IsEnabled = PaymentEditor.RequiredAmount == 0m || PaymentEditor.UnpaidAmount <= 0m;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmButton.IsEnabled) return;
        SelectedPayments = PaymentEditor.RequiredAmount > 0m ? PaymentEditor.BuildPayments() : [];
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
