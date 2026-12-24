using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class TrafficAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private List<TrafficBucketDto> _buckets = [];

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
        int.TryParse((DayOfWeekCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var dow);
        try
        {
            using (_session.BeginAdminScope())
            {
                _buckets = await _finance.GetTrafficAnalysisAsync(dow > 0 ? dow : null);
            }

            TrafficGrid.ItemsSource = _buckets.Where(x => x.OrderCount > 0).ToList();
            var peak = _buckets.OrderByDescending(x => x.SalesAmount).FirstOrDefault();
            PeakHintText.Text = peak is not null && peak.OrderCount > 0
                ? $"黄金高峰时段：{peak.Label}（¥{peak.SalesAmount:N2} / {peak.OrderCount} 笔）"
                : "暂无客流交易数据";
            RenderChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载客流分析失败：{ex.Message}");
        }
    }

    private void RenderChart()
    {
        if (_buckets.Count == 0) return;
        NebulaChartRenderer.RenderBarChart(
            HourlyCanvas,
            _buckets.Select(x => x.Label).ToList(),
            _buckets.Select(x => x.SalesAmount).ToList(),
            NebulaChartRenderer.Palette[0]);
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
}
