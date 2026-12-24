using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class DashboardPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private DashboardSummaryDto? _data;
    private string _activeRange = "today";

    public DashboardPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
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
                _data = await _finance.GetDashboardSummaryAsync(_activeRange);
            }

            UpdateRangeButtonStyles();
            BindData(_data);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载经营仪表盘失败：{ex.Message}");
        }
    }

    private void BindData(DashboardSummaryDto data)
    {
        var (prefix, trendTitle) = _activeRange switch
        {
            "month" => ("本月", "本月每日营收与净利润趋势"),
            "year" => ("本年", "本年各月营收与净利润趋势"),
            "total" => ("累计", "历年营收与净利润趋势"),
            _ => ("今日", "近 7 日销售额与净利润趋势")
        };

        DateHintText.Text = $"统计截止：{DateTime.Now:yyyy-MM-dd HH:mm}（已排除撤销单并实时扣除售后退款）";
        TrendTitleText.Text = trendTitle;

        var kpi = _activeRange switch
        {
            "month" => data.Month,
            "year" => data.Year,
            "total" => data.Total,
            _ => data.Today
        };

        LblSales.Text = $"{prefix}实收营业额";
        LblProfit.Text = $"{prefix}净利润";
        LblAsp.Text = $"{prefix}客单价";
        LblOrders.Text = $"{prefix}交易单量";

        KpiSales.Text = $"¥{kpi.SaleCount:N2}";
        KpiProfit.Text = $"¥{kpi.Profit:N2}";
        KpiAsp.Text = $"¥{kpi.AvgOrderValue:N2}";
        KpiOrders.Text = $"{kpi.OrderCount} 单";

        SetTrendText(TrendSales, kpi.SalesTrendPercent);
        SetTrendText(TrendProfit, kpi.ProfitTrendPercent);
        SetTrendText(TrendAsp, kpi.AspTrendPercent);
        SetTrendText(TrendOrders, kpi.OrdersTrendPercent);

        var isTotal = string.Equals(_activeRange, "total", StringComparison.Ordinal);
        InventoryCard.Visibility = isTotal ? Visibility.Visible : Visibility.Collapsed;
        KpiInventory.Text = $"¥{data.InventoryValue:N2}";

        // 智能经营预警
        if (data.Alerts.Count > 0)
        {
            AlertsList.Visibility = Visibility.Visible;
            AlertsList.ItemsSource = data.Alerts.Select(MapAlert).ToList();
        }
        else
        {
            AlertsList.Visibility = Visibility.Collapsed;
            AlertsList.ItemsSource = null;
        }

        // 品牌销售额分布
        if (data.BrandSales.Count > 0)
        {
            BrandSalesEmptyText.Visibility = Visibility.Collapsed;
            BrandSalesList.ItemsSource = data.BrandSales.Select((b, idx) => new BrandSalesRow
            {
                BrandName = b.BrandName,
                SharePercent = (double)b.SharePercent,
                SummaryText = $"¥{b.SalesAmount:N2}（{b.SharePercent:0.#}%）",
                BarBrush = new SolidColorBrush(NebulaChartRenderer.Palette[idx % NebulaChartRenderer.Palette.Length])
            }).ToList();
        }
        else
        {
            BrandSalesEmptyText.Visibility = Visibility.Visible;
            BrandSalesList.ItemsSource = null;
        }

        // 品牌高等级会员分布矩阵
        TotalMembersBadge.Text = $"活跃会员总计：{data.TotalActiveMembers} 人";
        if (data.MemberLevelMatrix.Count > 0)
        {
            MemberMatrixEmptyText.Visibility = Visibility.Collapsed;
            var grouped = data.MemberLevelMatrix
                .GroupBy(x => x.BrandName)
                .Select((g, bIdx) =>
                {
                    var brandTotal = g.Sum(x => x.MemberCount);
                    var maxInBrand = Math.Max(1, g.Max(x => x.MemberCount));
                    return new BrandMatrixCard
                    {
                        BrandName = g.Key,
                        BrandTotalText = $"共 {brandTotal} 人",
                        Levels = g.Select((lv, lIdx) => new BrandLevelRow
                        {
                            LevelDisplayName = lv.LevelDisplayName,
                            CountText = $"{lv.MemberCount} 人",
                            SharePercent = brandTotal > 0 ? Math.Round(lv.MemberCount * 100.0 / maxInBrand, 1) : 0,
                            BarBrush = new SolidColorBrush(NebulaChartRenderer.Palette[(bIdx + lIdx) % NebulaChartRenderer.Palette.Length])
                        }).ToList()
                    };
                })
                .ToList();
            MemberMatrixList.ItemsSource = grouped;
        }
        else
        {
            MemberMatrixEmptyText.Visibility = Visibility.Visible;
            MemberMatrixList.ItemsSource = null;
        }

        RenderChart();
    }

    private void SetTrendText(TextBlock target, decimal? trend)
    {
        if (trend is null)
        {
            target.Text = _activeRange == "total" ? "全周期累计口径" : "较基准：暂无对比数据";
            target.Foreground = (Brush)FindResource("TextMutedBrush");
            return;
        }

        var sign = trend.Value >= 0 ? "+" : string.Empty;
        var label = _activeRange == "today" ? "较 7 日均值" : "较上期";
        target.Text = $"{label} {sign}{trend.Value:0.#}%";
        target.Foreground = trend.Value >= 0
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("DangerBrush");
    }

    private void UpdateRangeButtonStyles()
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnToday.Style = _activeRange == "today" ? soft : outline;
        BtnMonth.Style = _activeRange == "month" ? soft : outline;
        BtnYear.Style = _activeRange == "year" ? soft : outline;
        BtnTotal.Style = _activeRange == "total" ? soft : outline;
    }

    private void RenderChart()
    {
        if (_data is null || _data.TrendSeries.Count == 0) return;
        NebulaChartRenderer.RenderLineChart(
            TrendCanvas,
            _data.TrendSeries.Select(x => x.DateLabel).ToList(),
            [
                ("实收营业额", _data.TrendSeries.Select(x => x.NetSales).ToList(), NebulaChartRenderer.Palette[0]),
                ("净利润", _data.TrendSeries.Select(x => x.GrossProfit).ToList(), NebulaChartRenderer.Palette[1])
            ]);
    }

    private static AlertRow MapAlert(DashboardAlertDto alert)
    {
        return alert.Level switch
        {
            "error" => new AlertRow(alert.Title, alert.Description,
                new SolidColorBrush(Color.FromRgb(254, 242, 242)),
                new SolidColorBrush(Color.FromRgb(252, 165, 165)),
                new SolidColorBrush(Color.FromRgb(220, 38, 38))),
            "warning" => new AlertRow(alert.Title, alert.Description,
                new SolidColorBrush(Color.FromRgb(255, 251, 235)),
                new SolidColorBrush(Color.FromRgb(252, 211, 77)),
                new SolidColorBrush(Color.FromRgb(217, 119, 6))),
            "success" => new AlertRow(alert.Title, alert.Description,
                new SolidColorBrush(Color.FromRgb(236, 253, 245)),
                new SolidColorBrush(Color.FromRgb(167, 243, 208)),
                new SolidColorBrush(Color.FromRgb(5, 150, 105))),
            _ => new AlertRow(alert.Title, alert.Description,
                new SolidColorBrush(Color.FromRgb(237, 237, 252)),
                new SolidColorBrush(Color.FromRgb(199, 210, 254)),
                new SolidColorBrush(Color.FromRgb(102, 126, 234)))
        };
    }

    private void OnRangeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string range } && !string.Equals(_activeRange, range, StringComparison.Ordinal))
        {
            _activeRange = range;
            _ = LoadAsync();
        }
    }

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed record AlertRow(string Title, string Description, Brush BackgroundBrush, Brush BorderBrush, Brush ForegroundBrush);

    private sealed class BrandSalesRow
    {
        public string BrandName { get; init; } = string.Empty;
        public double SharePercent { get; init; }
        public string SummaryText { get; init; } = string.Empty;
        public Brush BarBrush { get; init; } = Brushes.CornflowerBlue;
    }

    private sealed class BrandMatrixCard
    {
        public string BrandName { get; init; } = string.Empty;
        public string BrandTotalText { get; init; } = string.Empty;
        public IReadOnlyList<BrandLevelRow> Levels { get; init; } = [];
    }

    private sealed class BrandLevelRow
    {
        public string LevelDisplayName { get; init; } = string.Empty;
        public string CountText { get; init; } = string.Empty;
        public double SharePercent { get; init; }
        public Brush BarBrush { get; init; } = Brushes.CornflowerBlue;
    }
}
