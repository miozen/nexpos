using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PayChannelAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private PayChannelAnalysisDto? _data;

    public PayChannelAnalysisPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6);
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyPayChannelAnalysis;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-6);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetPayChannelAnalysisAsync(start, end);
            }

            TotalHeaderText.Text = $"区间合计：¥{_data.TotalAmount:N2}";
            ChannelGrid.ItemsSource = _data.Channels;
            ChannelBarsList.ItemsSource = _data.Channels.Select((c, idx) => new ChannelBarRow
            {
                ChannelName = c.ChannelName,
                SharePercent = (double)c.SharePercent,
                SummaryText = $"¥{c.Amount:N2}（{c.SharePercent:0.#}%）",
                BarBrush = new SolidColorBrush(NebulaChartRenderer.Palette[idx % NebulaChartRenderer.Palette.Length])
            }).ToList();
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载支付渠道分析失败：{ex.Message}");
        }
    }

    private void RenderChart()
    {
        if (_data is null || _data.DailyTrend.Count == 0) return;
        NebulaChartRenderer.RenderLineChart(
            DailyTrendCanvas,
            _data.DailyTrend.Select(x => x.DateLabel).ToList(),
            [
                ("净销售额", _data.DailyTrend.Select(x => x.NetSales).ToList(), NebulaChartRenderer.Palette[0]),
                ("聚合扫码", _data.DailyTrend.Select(x => x.ScanPay).ToList(), NebulaChartRenderer.Palette[1]),
                ("现金收款", _data.DailyTrend.Select(x => x.CashPay).ToList(), NebulaChartRenderer.Palette[2])
            ]);
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void On7DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnThisMonthClick(object sender, RoutedEventArgs e) { var t = DateTime.Today; StartDatePicker.SelectedDate = new DateTime(t.Year, t.Month, 1); EndDatePicker.SelectedDate = t; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class ChannelBarRow
    {
        public string ChannelName { get; init; } = string.Empty;
        public double SharePercent { get; init; }
        public string SummaryText { get; init; } = string.Empty;
        public Brush BarBrush { get; init; } = Brushes.CornflowerBlue;
    }
}
