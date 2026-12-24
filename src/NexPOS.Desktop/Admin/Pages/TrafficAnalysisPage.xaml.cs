using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class TrafficAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private IReadOnlyList<TrafficBucketDto> _buckets = [];
    private string _metricMode = "avg_sales";

    public TrafficAnalysisPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyTrafficAnalysis;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var dow = DayOfWeekCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var parsed)
            ? parsed : 0;
        try
        {
            using (_session.BeginAdminScope())
            {
                _buckets = await _finance.GetTrafficAnalysisAsync(dow);
            }

            TrafficGrid.ItemsSource = _buckets.Select(b => new TrafficRowView(b)).ToList();

            var peak = _buckets.OrderByDescending(x => x.AvgSalesAmount).FirstOrDefault();
            PeakHintText.Text = peak is not null && peak.AvgSalesAmount > 0
                ? $"黄金高峰时段：{peak.Label}（日均 ¥{peak.AvgSalesAmount:N2} / {peak.AvgOrderCount:0.##} 单）"
                : "近 28 天暂无成交客流数据";

            var outHours = _buckets.Where(x => string.Equals(x.Suggestion, "OUT", StringComparison.Ordinal)).Select(x => x.Label).ToList();
            if (outHours.Count > 0)
            {
                IdleWindowBanner.Background = new SolidColorBrush(Color.FromRgb(236, 253, 245));
                IdleWindowBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(167, 243, 208));
                IdleWindowTitle.Foreground = (Brush)FindResource("SuccessBrush");
                IdleWindowTitle.Text = "建议空闲窗口（09:00–21:00）：";
                IdleWindowText.Text = $"{string.Join("、", outHours)}（日均产出 < ¥50 且日均单量 < 1 单，可安排理货/盘点）";
            }
            else
            {
                IdleWindowBanner.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235));
                IdleWindowBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));
                IdleWindowTitle.Foreground = (Brush)FindResource("WarningBrush");
                IdleWindowTitle.Text = "值守建议：";
                IdleWindowText.Text = "建议全天留守：此日 09:00–21:00 营业窗口内无显著空闲时段。";
            }

            var sampleDays = _buckets.FirstOrDefault()?.SampleDays ?? 28m;
            SampleDescText.Text = dow == 0
                ? $"当前为「28天全盘平均」模式，统计周期回溯近 28 天（采样分母：{sampleDays:0} 天），平滑单日波动。"
                : $"当前为「按单星期筛选」模式，回溯近 28 天内对应星期数据（采样分母：{sampleDays:0} 个工作日）。";

            UpdateMetricButtons();
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载客流分析失败：{ex.Message}");
        }
    }

    private void UpdateMetricButtons()
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnAvgSales.Style = _metricMode == "avg_sales" ? soft : outline;
        BtnAvgOrders.Style = _metricMode == "avg_orders" ? soft : outline;
        BtnTotalSales.Style = _metricMode == "total_sales" ? soft : outline;
    }

    private void RenderChart()
    {
        if (_buckets.Count == 0) return;
        var labels = _buckets.Select(x => $"{x.Key:00}").ToList();
        switch (_metricMode)
        {
            case "avg_orders":
                ChartTitleText.Text = "24 小时客流日均单量分布（00:00 ～ 23:00）";
                NebulaChartRenderer.RenderBarChart(HourlyCanvas, labels, _buckets.Select(x => x.AvgOrderCount).ToList(),
                    NebulaChartRenderer.Palette[1], valuePrefix: "", valueSuffix: "单");
                break;
            case "total_sales":
                ChartTitleText.Text = "24 小时客流 28 天累计产出分布（00:00 ～ 23:00）";
                NebulaChartRenderer.RenderBarChart(HourlyCanvas, labels, _buckets.Select(x => x.TotalSalesAmount).ToList(),
                    NebulaChartRenderer.Palette[4], valuePrefix: "¥");
                break;
            default:
                ChartTitleText.Text = "24 小时客流日均产出分布（00:00 ～ 23:00）";
                NebulaChartRenderer.RenderBarChart(HourlyCanvas, labels, _buckets.Select(x => x.AvgSalesAmount).ToList(),
                    NebulaChartRenderer.Palette[0], valuePrefix: "¥");
                break;
        }
    }

    private void OnMetricClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            _metricMode = mode;
            UpdateMetricButtons();
            RenderChart();
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class TrafficRowView(TrafficBucketDto b)
    {
        public string Label => b.Label;
        public decimal AvgSalesAmount => b.AvgSalesAmount;
        public decimal AvgOrderCount => b.AvgOrderCount;
        public decimal TotalSalesAmount => b.TotalSalesAmount;
        public int TotalOrderCount => b.TotalOrderCount;
        public decimal AvgTicket => b.AvgTicket;
        public string SuggestionText => string.Equals(b.Suggestion, "OUT", StringComparison.Ordinal) ? "空闲可调休" : "建议留守";
    }
}
