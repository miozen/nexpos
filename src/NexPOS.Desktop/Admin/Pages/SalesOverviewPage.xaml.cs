using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class SalesOverviewPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private SalesOverviewDto? _data;

    public SalesOverviewPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySalesOverview;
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
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetSalesOverviewAsync(start, end);
            }

            KpiSales.Text = $"¥{_data.NetSales:N2}";
            KpiProfit.Text = $"¥{_data.GrossProfit:N2}";
            KpiOrders.Text = $"{_data.OrderCount} 单";
            KpiTicket.Text = $"¥{_data.AvgTicket:N2}";
            KpiMargin.Text = $"{_data.ProfitMarginPercent:0.#}%";
            DailyGrid.ItemsSource = _data.DailySeries.Reverse().ToList();
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载销售大盘失败：{ex.Message}");
        }
    }

    private void RenderChart()
    {
        if (_data is null) return;
        NebulaChartRenderer.RenderLineChart(
            SalesCanvas,
            _data.DailySeries.Select(x => x.DateLabel).ToList(),
            [
                ("净销售额", _data.DailySeries.Select(x => x.NetSales).ToList(), NebulaChartRenderer.Palette[0]),
                ("毛利额", _data.DailySeries.Select(x => x.GrossProfit).ToList(), NebulaChartRenderer.Palette[1])
            ]);
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnTodayClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On7DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnMonthClick(object sender, RoutedEventArgs e) { var t = DateTime.Today; StartDatePicker.SelectedDate = new DateTime(t.Year, t.Month, 1); EndDatePicker.SelectedDate = t; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
}
