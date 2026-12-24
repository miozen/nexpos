using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class DashboardPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private DashboardSummaryDto? _data;

    public DashboardPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        DateHintText.Text = $"统计日期：{DateTime.Today:yyyy-MM-dd} · 实时本地数据库核算";
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyDashboard;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetDashboardSummaryAsync();
            }

            KpiTodaySales.Text = $"¥{_data.TodayNetSales:N2}";
            KpiTodayProfit.Text = $"¥{_data.TodayGrossProfit:N2}";
            KpiTodayOrders.Text = $"{_data.TodayOrderCount} 单";
            KpiTodayRecharge.Text = $"¥{_data.TodayRechargeIncome:N2}";
            KpiLiability.Text = $"¥{_data.TotalMemberBalanceLiability:N2}";
            RecentOrdersGrid.ItemsSource = _data.RecentOrders;
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载仪表盘失败：{ex.Message}");
        }
    }

    private void RenderChart()
    {
        if (_data is null) return;
        var labels = _data.Last7Days.Select(x => x.DateLabel).ToList();
        var sales = _data.Last7Days.Select(x => x.NetSales).ToList();
        var profit = _data.Last7Days.Select(x => x.GrossProfit).ToList();
        NebulaChartRenderer.RenderLineChart(TrendCanvas, labels,
        [
            ("净销售额", sales, NebulaChartRenderer.Palette[0]),
            ("毛利额", profit, NebulaChartRenderer.Palette[1])
        ]);
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
}
