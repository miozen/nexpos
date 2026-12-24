using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

public partial class ShiftHandoverPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private readonly ReceiptPrintCoordinator? _receiptPrint;
    private ShiftHandoverDto? _data;

    public ShiftHandoverPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        ReceiptPrintCoordinator? receiptPrint = null)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        _receiptPrint = receiptPrint;
        ShiftDatePicker.SelectedDate = DateTime.Today;
        Loaded += async (_, _) => await CalcAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyShiftHandover;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task CalcAsync()
    {
        var date = ShiftDatePicker.SelectedDate ?? DateTime.Today;
        if (!TimeSpan.TryParse(ShiftTimeBox.Text.Trim(), out var tod))
        {
            tod = new TimeSpan(8, 0, 0);
        }

        var startLocal = date.Date + tod;
        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetShiftHandoverAsync(startLocal, DateTime.Now, CashierBox.Text.Trim());
            }

            HeaderMetaText.Text = $"核算时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            CashierText.Text = _data.CashierName;
            PeriodText.Text = $"{_data.ShiftStartTime:MM-dd HH:mm} 至 {_data.ShiftEndTime:MM-dd HH:mm}";
            OrderCountText.Text = $"{_data.OrderCount} 笔";
            CashPayText.Text = $"¥{_data.CashPay:N2}";
            ScanPayText.Text = $"¥{_data.ScanPay:N2}";
            ScanBreakdownList.ItemsSource = _data.ScanPayBreakdown;
            BalancePayText.Text = $"¥{_data.BalancePay:N2}";
            GrossReceivedText.Text = $"¥{_data.GrossReceived:N2}";
            RefundText.Text = $"- ¥{_data.RefundAmount:N2}";
            NetIncomeText.Text = $"¥{_data.NetIncome:N2}";
            MemberCouponText.Text = $"¥{_data.MemberCouponPay:N2}";
            VoucherLabelText.Text = $"满减券抵扣（共核销 {_data.VoucherCount} 张）";
            VoucherDiscountText.Text = $"¥{_data.VoucherDiscount:N2}";
            WaivedCouponText.Text = $"¥{_data.WaivedCouponAmount:N2}";
            ManualDiscountText.Text = $"¥{_data.ManualDiscount:N2}";
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"核算交接班对账单失败：{ex.Message}");
        }
    }

    private void OnCalcClick(object sender, RoutedEventArgs e) => _ = CalcAsync();

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (_data is null) return;
        if (_receiptPrint is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前环境未装配小票打印服务，请使用「复制对账单摘要」。");
            return;
        }

        var printed = _receiptPrint.PrintShiftHandover(_data);
        if (printed)
        {
            FeedbackBar.Show(FeedbackLevel.Success, "交接班对账单已发送至默认热敏打印机。");
        }
        else
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "未检测到可用默认打印机，已跳过热敏打印；可先「复制对账单摘要」留存。");
        }
    }

    private void OnCopySummaryClick(object sender, RoutedEventArgs e)
    {
        if (_data is null) return;
        var text =
            $"【NexPOS 门店交接班对账单】\n" +
            $"收银员：{_data.CashierName}\n" +
            $"时段：{_data.ShiftStartTime:yyyy-MM-dd HH:mm} ~ {_data.ShiftEndTime:yyyy-MM-dd HH:mm}\n" +
            $"现金支付：¥{_data.CashPay:N2} | 聚合扫码：¥{_data.ScanPay:N2} | 会员余额：¥{_data.BalancePay:N2}\n" +
            $"全渠道实收：¥{_data.GrossReceived:N2} | 退款冲回：-¥{_data.RefundAmount:N2} | 净收总额：¥{_data.NetIncome:N2}\n" +
            $"会员券核销：¥{_data.MemberCouponPay:N2} | 满减券抵扣：¥{_data.VoucherDiscount:N2}（{_data.VoucherCount}张） | 手工优惠：¥{_data.ManualDiscount:N2}";
        Clipboard.SetText(text);
        FeedbackBar.Show(FeedbackLevel.Success, "已复制交接班对账单摘要到剪贴板。");
    }
}
