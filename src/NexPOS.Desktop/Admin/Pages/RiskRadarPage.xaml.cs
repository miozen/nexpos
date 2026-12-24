using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

public partial class RiskRadarPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly OrderQueryService _orderQuery;
    private readonly OrderRefundService _orderRefund;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly CurrentUserSession _session;

    public RiskRadarPage(
        FinanceAnalyticsService finance,
        OrderQueryService orderQuery,
        OrderRefundService orderRefund,
        ReceiptPrintCoordinator receiptPrint,
        CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _orderQuery = orderQuery;
        _orderRefund = orderRefund;
        _receiptPrint = receiptPrint;
        _session = session;

        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);

        DataGridRowInteractions.Attach(
            AbnormalOrdersGrid,
            item => { if (item is AbnormalRow r) OpenOrder(r.OrderNo); },
            item => item is AbnormalRow r
                ? DataGridRowInteractions.CreateMenu(DataGridRowInteractions.CreateItem("查看订单详情", () => OpenOrder(r.OrderNo)))
                : null);

        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyRiskRadar;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            RiskRadarDto dto;
            using (_session.BeginAdminScope())
            {
                dto = await _finance.GetRiskRadarAsync(start, end);
            }

            KpiAbnormalText.Text = $"{dto.AbnormalOrderCount} 笔";
            KpiLossText.Text = $"¥{dto.TotalLossAmount:N2}";
            KpiManualText.Text = $"¥{dto.TotalManualDiscount:N2}";
            KpiRefundText.Text = $"{dto.TotalRefundCount} 次";
            CashierRiskGrid.ItemsSource = dto.CashierRisks;
            AbnormalOrdersGrid.ItemsSource = dto.AbnormalOrders.Select(x => new AbnormalRow(x)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"风控扫描失败：{ex.Message}");
        }
    }

    private async void OpenOrder(string orderNo)
    {
        try
        {
            OrderDetailView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _orderQuery.GetDetailAsync(orderNo);
            }

            if (detail is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, $"未找到订单：{orderNo}");
                return;
            }

            new OrderDetailWindow(detail)
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"打开订单详情失败：{ex.Message}");
        }
    }

    private void On7DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class AbnormalRow
    {
        public AbnormalRow(AbnormalOrderRiskDto source) => Source = source;
        public AbnormalOrderRiskDto Source { get; }
        public string TimeText => Source.PaymentTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string OrderNo => Source.OrderNo;
        public string CashierName => Source.CashierName;
        public string RiskTag => Source.RiskTag;
        public decimal ManualDiscountAmount => Source.ManualDiscountAmount;
        public decimal GrossProfit => Source.GrossProfit;
    }
}
