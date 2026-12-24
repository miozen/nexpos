using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NexPOS.Application.Marketing;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class MarketingBoardPage : UserControl, IAdminPage
{
    private static readonly Color[] PaletteColors =
    [
        Color.FromRgb(102, 126, 234), // Nebula Primary
        Color.FromRgb(16, 185, 129),  // Emerald
        Color.FromRgb(245, 158, 11),  // Amber
        Color.FromRgb(239, 68, 68),   // Rose
        Color.FromRgb(139, 92, 246)   // Violet
    ];

    private readonly MarketingCouponService _marketingService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<TopGoodsCheckRow> _topGoods = [];
    private GoodsTrendResultDto? _lastTrend;
    private bool _suppressCheck;

    public MarketingBoardPage(
        MarketingCouponService marketingService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _marketingService = marketingService;
        _session = session;
        _stateStore = stateStore;

        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);

        Loaded += async (_, _) => await LoadBoardAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMarketingBoard;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadBoardAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        if (end < start) (start, end) = (end, start);

        try
        {
            MarketingBoardDto board;
            using (_session.BeginAdminScope())
            {
                board = await _marketingService.GetMarketingBoardAsync(start, end);
            }

            KpiSalesText.Text = $"¥{board.TotalNetSales:N2}";
            KpiQtyText.Text = $"{board.TotalNetQty:0.##} 件";
            KpiGoodsText.Text = $"{board.ActiveGoodsCount} 款";
            KpiCatText.Text = $"{board.ActiveCategoryCount} 类";

            CategoryRankGrid.ItemsSource = board.Categories;
            CategoryBarsList.ItemsSource = board.Categories
                .Select((c, idx) => new CategoryBarRow(c, new SolidColorBrush(PaletteColors[idx % PaletteColors.Length])))
                .ToList();

            _topGoods = board.TopGoods.Select(g => new TopGoodsCheckRow(g)).ToList();
            // 默认勾选前 3 个畅销单品，开箱即可见动销折线趋势
            _suppressCheck = true;
            foreach (var item in _topGoods.Take(3))
            {
                item.IsSelected = true;
            }
            _suppressCheck = false;

            TopGoodsGrid.ItemsSource = _topGoods;
            await LoadTrendAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载营销作战看板失败：{ex.Message}");
        }
    }

    private async Task LoadTrendAsync()
    {
        var selectedIds = _topGoods.Where(x => x.IsSelected).Select(x => x.GoodsId).ToList();
        SelectedCompareHint.Text = $"已勾选 {selectedIds.Count}/5 个单品对比趋势";

        if (selectedIds.Count == 0)
        {
            _lastTrend = null;
            RenderTrendChart();
            return;
        }

        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            using (_session.BeginAdminScope())
            {
                _lastTrend = await _marketingService.GetGoodsTrendAsync(start, end, selectedIds);
            }

            RenderTrendChart();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载单品趋势失败：{ex.Message}");
        }
    }

    private void OnGoodsCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressCheck) return;
        var selected = _topGoods.Where(x => x.IsSelected).ToList();
        if (selected.Count > 5 && sender is CheckBox cb)
        {
            _suppressCheck = true;
            cb.IsChecked = false;
            _suppressCheck = false;
            FeedbackBar.Show(FeedbackLevel.Warning, "最多同时勾选 5 个单品进行动销趋势对比。");
            return;
        }

        _ = LoadTrendAsync();
    }

    private void OnTrendCanvasSizeChanged(object sender, SizeChangedEventArgs e) => RenderTrendChart();

    private void RenderTrendChart()
    {
        TrendCanvas.Children.Clear();
        TrendLegendPanel.Children.Clear();

        if (_lastTrend is null || _lastTrend.Series.Count == 0 || _lastTrend.DateLabels.Count == 0)
        {
            TrendEmptyHint.Visibility = Visibility.Visible;
            return;
        }

        TrendEmptyHint.Visibility = Visibility.Collapsed;

        // 渲染图例
        for (var i = 0; i < _lastTrend.Series.Count; i++)
        {
            var s = _lastTrend.Series[i];
            var brush = new SolidColorBrush(PaletteColors[i % PaletteColors.Length]);
            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
            legend.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            legend.Children.Add(new TextBlock { Text = s.GoodsName, FontSize = 11, Foreground = (Brush)FindResource("TextSecondaryBrush"), MaxWidth = 90, TextTrimming = TextTrimming.CharacterEllipsis });
            TrendLegendPanel.Children.Add(legend);
        }

        var w = TrendCanvas.ActualWidth;
        var h = TrendCanvas.ActualHeight;
        if (w < 80 || h < 60) return;

        const double padLeft = 46;
        const double padRight = 14;
        const double padTop = 14;
        const double padBottom = 24;
        var plotW = w - padLeft - padRight;
        var plotH = h - padTop - padBottom;

        var maxVal = _lastTrend.Series.SelectMany(s => s.DailySalesAmounts).DefaultIfEmpty(0m).Max();
        if (maxVal <= 0m) maxVal = 100m;

        // 水平参考网格线（4 条）
        var gridBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var labelBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        for (var step = 0; step <= 3; step++)
        {
            var y = padTop + plotH * (1.0 - step / 3.0);
            var line = new Line { X1 = padLeft, Y1 = y, X2 = w - padRight, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 };
            TrendCanvas.Children.Add(line);

            var tickVal = maxVal * step / 3m;
            var tb = new TextBlock { Text = $"¥{tickVal:0}", FontSize = 10, Foreground = labelBrush };
            Canvas.SetLeft(tb, 2);
            Canvas.SetTop(tb, y - 7);
            TrendCanvas.Children.Add(tb);
        }

        var count = _lastTrend.DateLabels.Count;
        var stepX = count > 1 ? plotW / (count - 1) : 0;

        // X 轴稀疏标签（最多 6 个）
        var labelStride = Math.Max(1, count / 6);
        for (var i = 0; i < count; i += labelStride)
        {
            var x = padLeft + (count > 1 ? i * stepX : plotW / 2);
            var tb = new TextBlock { Text = _lastTrend.DateLabels[i], FontSize = 10, Foreground = labelBrush };
            Canvas.SetLeft(tb, Math.Max(padLeft, Math.Min(w - 36, x - 14)));
            Canvas.SetTop(tb, h - 18);
            TrendCanvas.Children.Add(tb);
        }

        // 多系列折线与数据点
        for (var sIdx = 0; sIdx < _lastTrend.Series.Count; sIdx++)
        {
            var series = _lastTrend.Series[sIdx];
            var brush = new SolidColorBrush(PaletteColors[sIdx % PaletteColors.Length]);
            var poly = new Polyline { Stroke = brush, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round };

            for (var i = 0; i < series.DailySalesAmounts.Count; i++)
            {
                var val = series.DailySalesAmounts[i];
                var x = padLeft + (count > 1 ? i * stepX : plotW / 2);
                var y = padTop + plotH * (1.0 - (double)(val / maxVal));
                poly.Points.Add(new Point(x, y));

                if (val > 0m)
                {
                    var dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = brush,
                        ToolTip = $"{series.GoodsName} ({_lastTrend.DateLabels[i]}): ¥{val:N2} / {series.DailySalesQuantities[i]:0.##}件"
                    };
                    Canvas.SetLeft(dot, x - 3);
                    Canvas.SetTop(dot, y - 3);
                    TrendCanvas.Children.Add(dot);
                }
            }

            TrendCanvas.Children.Add(poly);
        }
    }

    private void OnRangeTodayClick(object sender, RoutedEventArgs e)
    {
        StartDatePicker.SelectedDate = DateTime.Today;
        EndDatePicker.SelectedDate = DateTime.Today;
        _ = LoadBoardAsync();
    }

    private void OnRange7DaysClick(object sender, RoutedEventArgs e)
    {
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6);
        EndDatePicker.SelectedDate = DateTime.Today;
        _ = LoadBoardAsync();
    }

    private void OnRange30DaysClick(object sender, RoutedEventArgs e)
    {
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        EndDatePicker.SelectedDate = DateTime.Today;
        _ = LoadBoardAsync();
    }

    private void OnRangeThisMonthClick(object sender, RoutedEventArgs e)
    {
        var today = DateTime.Today;
        StartDatePicker.SelectedDate = new DateTime(today.Year, today.Month, 1);
        EndDatePicker.SelectedDate = today;
        _ = LoadBoardAsync();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadBoardAsync();

    private sealed class CategoryBarRow
    {
        public CategoryBarRow(CategorySalesRankDto source, Brush barBrush)
        {
            CategoryName = source.CategoryName;
            SharePercent = (double)source.SharePercent;
            SummaryText = $"¥{source.SalesAmount:N2}（{source.SharePercent:0.#}%）";
            BarBrush = barBrush;
        }

        public string CategoryName { get; }
        public double SharePercent { get; }
        public string SummaryText { get; }
        public Brush BarBrush { get; }
    }

    private sealed class TopGoodsCheckRow
    {
        public TopGoodsCheckRow(TopGoodsRankDto source) => Source = source;
        public TopGoodsRankDto Source { get; }
        public long GoodsId => Source.GoodsId;
        public int Rank => Source.Rank;
        public string GoodsName => Source.GoodsName;
        public decimal SalesAmount => Source.SalesAmount;
        public string SalesQtyText => $"{Source.SalesQty:0.##} 件";
        public bool IsSelected { get; set; }
    }
}
