using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class BenefitReceiptDetailWindow : Window
{
    public BenefitReceiptDetailWindow(BenefitReceiptDetailDto dto)
    {
        InitializeComponent();

        ReceiptNoText.Text = dto.ReceiptNo;
        StatusText.Text = dto.StatusText;
        ReceiptTypeText.Text = dto.ReceiptTypeText;
        CreateTimeText.Text = dto.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        MemberNameText.Text = string.IsNullOrWhiteSpace(dto.MemberName) ? "—" : dto.MemberName;
        MemberPhoneText.Text = string.IsNullOrWhiteSpace(dto.MemberPhone) ? "—" : dto.MemberPhone;
        OperatorText.Text = string.IsNullOrWhiteSpace(dto.OperatorName) ? "—" : dto.OperatorName;
        TotalAmountText.Text = $"¥{dto.TotalAmount:N2}";
        RightDeductText.Text = $"¥{dto.RightDeductAmount:N2}";
        SupplementText.Text = $"¥{dto.SupplementAmount:N2}";
        ReasonText.Text = string.IsNullOrWhiteSpace(dto.Reason) ? "—" : dto.Reason;

        if (dto.Payments.Count == 0)
        {
            PaymentsGrid.Visibility = Visibility.Collapsed;
            EmptyPaymentsText.Visibility = Visibility.Visible;
        }
        else
        {
            PaymentsGrid.ItemsSource = dto.Payments;
            PaymentsGrid.Visibility = Visibility.Visible;
            EmptyPaymentsText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
