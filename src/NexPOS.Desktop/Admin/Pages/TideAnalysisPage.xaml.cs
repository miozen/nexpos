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

            RenderCharts();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载潮汐趋势失败：{ex.Message}");
        }
    }

    private void RenderCharts()
    {
        if (_data is null) return;
        NebulaChartRenderer.RenderBarChart(
            WeeklyCanvas,
            _data.WeeklyBuckets.Select(x => x.Label).ToList(),
            _data.WeeklyBuckets.Select(x => x.SalesAmount).ToList(),
            NebulaChartRenderer.Palette[0]);
        NebulaChartRenderer.RenderBarChart(
            MonthlyCanvas,
            _data.MonthlyBuckets.Select(x => x.Label).ToList(),
            _data.MonthlyBuckets.Select(x => x.SalesAmount).ToList(),
            NebulaChartRenderer.Palette[1]);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderCharts();
}
