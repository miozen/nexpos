using System.Text;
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
    private ShiftHandoverDto? _current;

    public ShiftHandoverPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        ReceiptPrintCoordinator? receiptPrint = null)
    {
        _ = receiptPrint;
        InitializeComponent();
        _finance = finance;
        _session = session;
        ShiftStartDatePicker.SelectedDate = DateTime.Today;
        ShiftEndDatePicker.SelectedDate = DateTime.Today;
        Loaded += async (_, _) => await InitializeAndLoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyShiftHandover;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task InitializeAndLoadAsync()
    {
        try
        {
            (DateTime StartLocal, DateTime EndLocal, DateTime? LastHandoverLocal, string? LastOperator) defaults;
            using (_session.BeginAdminScope())
            {
                defaults = await _finance.GetShiftHandoverDefaultsAsync();
            }

            ApplyRange(defaults.StartLocal, defaults.EndLocal);
            LastHandoverHintText.Text = defaults.LastHandoverLocal.HasValue
                ? $"上次交班：{defaults.LastHandoverLocal.Value:yyyy-MM-dd HH:mm:ss}（操作员：{defaults.LastOperator}），当前自动从上次交班起算。"
                : "尚无历史交班记录，当前自动从首笔营业订单（或今日 00:00）起算。";
        }
        catch
        {
            ApplyRange(DateTime.Today, DateTime.Now);
        }

        await LoadAsync();
    }

    private void ApplyRange(DateTime startLocal, DateTime endLocal)
    {
        ShiftStartDatePicker.SelectedDate = startLocal.Date;
        ShiftStartTimeBox.Text = startLocal.ToString("HH:mm:ss");
        ShiftEndDatePicker.SelectedDate = endLocal.Date;
        ShiftEndTimeBox.Text = endLocal.ToString("HH:mm:ss");
    }

    private (DateTime StartLocal, DateTime EndLocal) ReadSelectedRange()
    {
        var startDate = ShiftStartDatePicker.SelectedDate ?? DateTime.Today;
        if (!TimeSpan.TryParse(ShiftStartTimeBox.Text.Trim(), out var startTs))
        {
            startTs = TimeSpan.Zero;
        }

        var endDate = ShiftEndDatePicker.SelectedDate ?? DateTime.Today;
        DateTime endLocal;
        if (!string.IsNullOrWhiteSpace(ShiftEndTimeBox.Text) &&
            TimeSpan.TryParse(ShiftEndTimeBox.Text.Trim(), out var endTs))
        {
            endLocal = endDate.Date.Add(endTs);
        }
        else
        {
            endLocal = DateTime.Now;
        }

        var startLocal = startDate.Date.Add(startTs);
        if (endLocal < startLocal)
        {
            endLocal = startLocal;
        }

        return (startLocal, endLocal);
    }

    private async Task LoadAsync()
    {
        var (shiftStart, shiftEnd) = ReadSelectedRange();
        try
        {
            using (_session.BeginAdminScope())
            {
                _current = await _finance.GetShiftHandoverAsync(shiftStart, shiftEnd, CashierBox.Text);
            }

            HeaderMetaText.Text = $"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            CashierText.Text = _current.CashierName;
            PeriodText.Text = $"{_current.ShiftStartTime:yyyy-MM-dd HH:mm} 至 {_current.ShiftEndTime:yyyy-MM-dd HH:mm}";
            OrderCountText.Text = $"{_current.OrderCount} 笔";
            CashPayText.Text = $"¥{_current.CashPay:N2}";
            ScanPayText.Text = $"¥{_current.ScanPay:N2}";
            ScanBreakdownList.ItemsSource = _current.ScanPayBreakdown;
            BalancePayText.Text = $"¥{_current.BalancePay:N2}";
            GrossReceivedText.Text = $"¥{_current.GrossReceived:N2}";
            RefundText.Text = $"-¥{_current.RefundAmount:N2}";
            NetIncomeText.Text = $"¥{_current.NetIncome:N2}";

            RechargeCashText.Text = $"¥{_current.RechargeCashAmount:N2}";
            RechargeScanText.Text = $"¥{_current.RechargeScanAmount:N2}";
            CashRefundText.Text = $"-¥{_current.CashRefundAmount:N2}";
            ExpectedCashText.Text = $"¥{_current.ExpectedCashDrawerAmount:N2}";

            MemberCouponText.Text = $"¥{_current.MemberCouponPay:N2}";
            VoucherLabelText.Text = $"满减券抵扣（共 {_current.VoucherCount} 张）";
            VoucherDiscountText.Text = $"¥{_current.VoucherDiscount:N2}";
            WaivedCouponText.Text = $"¥{_current.WaivedCouponAmount:N2}";
            ManualDiscountText.Text = $"¥{_current.ManualDiscount:N2}";
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"核算交接班失败：{ex.Message}");
        }
    }

    private string BuildSummaryText()
    {
        if (_current is null) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("====== 门店交接班对账单 ======");
        sb.AppendLine($"收银员：{_current.CashierName}");
        sb.AppendLine($"核算时段：{_current.ShiftStartTime:yyyy-MM-dd HH:mm} ~ {_current.ShiftEndTime:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"当班单数：{_current.OrderCount} 笔");
        sb.AppendLine("------ 销售实收 ------");
        sb.AppendLine($"现金支付：¥{_current.CashPay:N2}");
        sb.AppendLine($"聚合扫码：¥{_current.ScanPay:N2}");
        foreach (var ch in _current.ScanPayBreakdown)
            sb.AppendLine($"  - {ch.ChannelName}：¥{ch.Amount:N2}");
        sb.AppendLine($"会员余额消费：¥{_current.BalancePay:N2}");
        sb.AppendLine($"销售实收总流水：¥{_current.GrossReceived:N2}");
        sb.AppendLine($"售后退款冲回：-¥{_current.RefundAmount:N2}");
        sb.AppendLine($"销售净收总额：¥{_current.NetIncome:N2}");
        sb.AppendLine("------ 储值与钱箱现金核对 ------");
        sb.AppendLine($"当班储值现金：¥{_current.RechargeCashAmount:N2}");
        sb.AppendLine($"当班储值扫码：¥{_current.RechargeScanAmount:N2}");
        sb.AppendLine($"现金退款扣减：-¥{_current.CashRefundAmount:N2}");
        sb.AppendLine($"钱箱现金应结存：¥{_current.ExpectedCashDrawerAmount:N2}");
        sb.AppendLine("------ 营销与券核销 ------");
        sb.AppendLine($"会员券核销：¥{_current.MemberCouponPay:N2}");
        sb.AppendLine($"满减券抵扣：¥{_current.VoucherDiscount:N2}（{_current.VoucherCount} 张）");
        sb.AppendLine($"店铺免券让利：¥{_current.WaivedCouponAmount:N2}");
        sb.AppendLine($"手工整单优惠：¥{_current.ManualDiscount:N2}");
        return sb.ToString();
    }

    private void OnCalcClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnSinceLastHandoverClick(object sender, RoutedEventArgs e) => _ = InitializeAndLoadAsync();

    private void OnTodayClick(object sender, RoutedEventArgs e)
    {
        ApplyRange(DateTime.Today, DateTime.Today.AddHours(23).AddMinutes(59).AddSeconds(59));
        _ = LoadAsync();
    }

    private bool _isConfirmingHandover;

    private async void OnConfirmHandoverClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirmingHandover) return;
        var (_, endLocal) = ReadSelectedRange();
        if (!NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "确认交接班",
                $"确定记录本次交接班截止时间为 {endLocal:yyyy-MM-dd HH:mm:ss} 吗？\n\n下次打开交班对账时将自动从该时刻起算。",
                confirmText: "确认交班"))
        {
            return;
        }

        _isConfirmingHandover = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _finance.ConfirmShiftHandoverAsync(endLocal);
            }

            LastHandoverHintText.Text = $"上次交班：{endLocal:yyyy-MM-dd HH:mm:ss}（操作员：{_session.AdminUser?.Username ?? _session.Current?.Username ?? "admin"}），下次将自动从该时刻起算。";
            FeedbackBar.Show(FeedbackLevel.Success, "交接班时间已记录。", autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"记录交接班失败：{ex.Message}");
        }
        finally
        {
            _isConfirmingHandover = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private void OnCopySummaryClick(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        try
        {
            Clipboard.SetText(BuildSummaryText());
            FeedbackBar.Show(FeedbackLevel.Success, "交接班对账单摘要已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, $"剪贴板暂被占用，请重试：{ex.Message}");
        }
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        try
        {
            var dlg = new PrintDialog();
            if (dlg.ShowDialog() == true)
            {
                var tb = new TextBlock
                {
                    Text = BuildSummaryText(),
                    FontFamily = new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI"),
                    FontSize = 12,
                    Margin = new Thickness(24)
                };
                dlg.PrintVisual(tb, "门店交接班对账单");
                FeedbackBar.Show(FeedbackLevel.Success, "交班单已发送至打印机。");
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"打印失败：{ex.Message}");
        }
    }
}
