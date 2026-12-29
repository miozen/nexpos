using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class BenefitPickupReceiptWindow : Window
{
    public BenefitPickupReceiptWindow(BenefitPickupReceiptDto dto)
    {
        InitializeComponent();

        Title = dto.PickupKind == "AMOUNT" ? "会员提货单（品牌权益包）" : "会员提货单（商品寄存）";
        PickupNoText.Text = dto.PickupNo;
        PickupTimeText.Text = dto.PickupTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        MemberNameText.Text = string.IsNullOrWhiteSpace(dto.MemberName) ? "—" : dto.MemberName;
        MemberPhoneText.Text = string.IsNullOrWhiteSpace(dto.MemberPhone) ? "—" : dto.MemberPhone;
        OperatorText.Text = string.IsNullOrWhiteSpace(dto.OperatorName) ? "—" : dto.OperatorName;
        StatusText.Text = dto.StatusText;

        if (!string.IsNullOrWhiteSpace(dto.Remark))
        {
            RemarkRow.Visibility = Visibility.Visible;
            RemarkText.Text = dto.Remark;
        }

        if (dto.PickupKind == "AMOUNT" && dto.GoodsAmount.HasValue)
        {
            AmountSummaryCard.Visibility = Visibility.Visible;
            GoodsAmountText.Text = $"¥{dto.GoodsAmount.Value:N2}";
            RightDeductText.Text = $"¥{(dto.RightDeductAmount ?? 0m):N2}";
            SupplementText.Text = $"¥{(dto.SupplementAmount ?? 0m):N2}";
            SupplementMethodText.Text = string.IsNullOrWhiteSpace(dto.SupplementPayMethodText) ? "无需补差" : dto.SupplementPayMethodText;
        }

        LinesGrid.ItemsSource = dto.Lines;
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
