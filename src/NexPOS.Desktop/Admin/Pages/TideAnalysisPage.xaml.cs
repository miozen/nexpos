using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class TideAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private TideAnalysisDto? _data;
    private string _activeTab = "weekly";
    private string _metricMode = "avg_sales";

    public TideAnalysisPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyTideAnalysis;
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
                _data = await _finance.GetTideAnalysisAsync();
            }

            BindActiveView();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载宏观潮汐分析失败：{ex.Message}");
        }
    }

    private void BindActiveView()
    {
        if (_data is null) return;
        UpdateButtons();

        var isWeekly = string.Equals(_activeTab, "weekly", StringComparison.Ordinal);
        var buckets = isWeekly ? _data.WeeklyBuckets : _data.MonthlyBuckets;
        TideGrid.ItemsSource = buckets;
        GridTitleText.Text = isWeekly ? "每周消费潮汐明细（周一至周日）" : "月内消费潮汐明细（1 日至 31 日）";
        SampleDescText.Text = isWeekly
            ? $"当前为「每周规律」视图：回溯近 180 天成交记录（采样周期分母：{_data.WeeklySampleCycles:0.#} 周），平滑单周波动。"
            : $"当前为「月内分布」视图：回溯近 365 天成交记录（采样周期分母：{_data.MonthlySampleCycles:0.#} 个月），识别发薪日与月末规律。";

        var peak = buckets.OrderByDescending(x => x.AvgSalesAmount).FirstOrDefault();
        PeakBadgeText.Text = peak is not null && peak.AvgSalesAmount > 0
            ? $"历史消费峰值：{peak.Label}（日均 ¥{peak.AvgSalesAmount:N2}）"
            : "暂无足够历史订单样本";

        RenderChart();
    }

    private void UpdateButtons()
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        TabWeeklyBtn.Style = _activeTab == "weekly" ? soft : outline;
        TabMonthlyBtn.Style = _activeTab == "monthly" ? soft : outline;
        BtnAvgSales.Style = _metricMode == "avg_sales" ? soft : outline;
        BtnAvgOrders.Style = _metricMode == "avg_orders" ? soft : outline;
        BtnTotalSales.Style = _metricMode == "total_sales" ? soft : outline;
    }

    private void RenderChart()
    {
        if (_data is null) return;
        var isWeekly = string.Equals(_activeTab, "weekly", StringComparison.Ordinal);
        var buckets = isWeekly ? _data.WeeklyBuckets : _data.MonthlyBuckets;
        var labels = isWeekly
            ? buckets.Select(x => x.Label).ToList()
            : buckets.Select(x => x.Key.ToString()).ToList();

        var prefix = isWeekly ? "每周消费潮汐分布（周一至周日 · " : "月内消费潮汐分布（1 日至 31 日 · ";
        switch (_metricMode)
        {
            case "avg_orders":
                ChartTitleText.Text = prefix + "日均单量）";
                NebulaChartRenderer.RenderBarChart(TideCanvas, labels, buckets.Select(x => x.AvgOrderCount).ToList(),
                    NebulaChartRenderer.Palette[1], valuePrefix: "", valueSuffix: "单");
                break;
            case "total_sales":
                ChartTitleText.Text = prefix + "周期累计产出）";
                NebulaChartRenderer.RenderBarChart(TideCanvas, labels, buckets.Select(x => x.TotalSalesAmount).ToList(),
                    NebulaChartRenderer.Palette[4], valuePrefix: "¥");
                break;
            default:
                ChartTitleText.Text = prefix + "日均产出）";
                NebulaChartRenderer.RenderBarChart(TideCanvas, labels, buckets.Select(x => x.AvgSalesAmount).ToList(),
                    isWeekly ? NebulaChartRenderer.Palette[0] : NebulaChartRenderer.Palette[4], valuePrefix: "¥");
                break;
        }
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab } && !string.Equals(_activeTab, tab, StringComparison.Ordinal))
        {
            _activeTab = tab;
            BindActiveView();
        }
    }

    private void OnMetricClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            _metricMode = mode;
            UpdateButtons();
            RenderChart();
        }
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
}
