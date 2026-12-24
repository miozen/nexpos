using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class FinanceTodayPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private FinanceTodayDto? _data;

    public FinanceTodayPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        QueryDatePicker.SelectedDate = DateTime.Today;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyFinanceToday;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var day = QueryDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetFinanceTodayAsync(day);
            }

            EqTotalText.Text = $"¥{_data.TotalAmount:N2}";
            EqCouponText.Text = $"¥{_data.ActualCouponDeduct:N2}";
            EqWaivedText.Text = $"¥{_data.WaivedCouponAmount:N2}";
            EqVoucherText.Text = $"¥{_data.VoucherAmount:N2}";
            EqManualText.Text = $"¥{_data.ManualDiscountAmount:N2}";
            EqPayText.Text = $"¥{_data.PayAmount:N2}";
            EqRefundText.Text = $"¥{_data.RefundAmount:N2}";
            EqNetText.Text = $"¥{_data.NetIncome:N2}";

            KpiProfitText.Text = $"¥{_data.GrossProfit:N2}";
            KpiExternalText.Text = $"¥{_data.ExternalIncome:N2}";
            KpiDebtText.Text = $"¥{_data.TotalDebt:N2}";
            ChannelsGrid.ItemsSource = _data.PayBreakdown;
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"核算日结财务失败：{ex.Message}");
        }
    }

    private void RenderChart()
    {
        if (_data is null) return;
        NebulaChartRenderer.RenderLineChart(
            TrendCanvas,
            _data.Last7Days.Select(x => x.DateLabel).ToList(),
            [
                ("扫码收款", _data.Last7Days.Select(x => x.ScanPay).ToList(), NebulaChartRenderer.Palette[0]),
                ("现金收款", _data.Last7Days.Select(x => x.CashPay).ToList(), NebulaChartRenderer.Palette[1]),
                ("充值实收", _data.Last7Days.Select(x => x.RechargeIncome).ToList(), NebulaChartRenderer.Palette[2]),
                ("总流入", _data.Last7Days.Select(x => x.TotalInflow).ToList(), NebulaChartRenderer.Palette[4]),
                ("退款冲回", _data.Last7Days.Select(x => x.RefundAmount).ToList(), NebulaChartRenderer.Palette[3])
            ]);
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
}
