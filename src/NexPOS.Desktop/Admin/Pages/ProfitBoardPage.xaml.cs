using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Admin.Pages;

public partial class ProfitBoardPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private ProductProfitReportDto? _report;
    private bool _groupByBrand;
    private bool _filtersReady;
    private int _currentPage = 1;
    private int _pageSize = 50;

    public ProfitBoardPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        GoodsManagementService? goodsService = null)
    {
        _ = goodsService;
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = LoadAsync(); };
        KeywordBox.Cleared += () => { _currentPage = 1; _ = LoadAsync(); };
        Pager.PageChanged += (p, s) => { _currentPage = p; _pageSize = s; _ = LoadAsync(); };
        Loaded += async (_, _) => await LoadAsync(refreshFilterOptions: true);
    }

    public string PageKey => AdminMenuTreeBuilder.KeyProfitBoard;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync(bool refreshFilterOptions = false)
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var catId = _filtersReady ? (CategoryFilterCombo.SelectedItem as FilterOption)?.Id : null;
        var brandId = _filtersReady ? (BrandFilterCombo.SelectedItem as FilterOption)?.Id : null;
        var profitFilter = (ProfitFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";
        var sortBy = (SortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "PROFIT_DESC";

        try
        {
            using (_session.BeginAdminScope())
            {
                _report = await _finance.GetProductProfitReportAsync(
                    start, end, KeywordBox.Text,
                    catId > 0 ? catId : null,
                    brandId > 0 ? brandId : null,
                    profitFilter, sortBy,
                    _currentPage, _pageSize);
            }

            if (refreshFilterOptions || !_filtersReady)
            {
                _filtersReady = false;
                var cats = new List<FilterOption> { new(0, "全部分类") };
                cats.AddRange(_report.CategorySummaries.Where(x => x.GroupId.HasValue).Select(x => new FilterOption(x.GroupId!.Value, x.GroupName)));
                CategoryFilterCombo.ItemsSource = cats;
                CategoryFilterCombo.SelectedIndex = 0;

                var brands = new List<FilterOption> { new(0, "全部品牌") };
                brands.AddRange(_report.BrandSummaries.Where(x => x.GroupId.HasValue).Select(x => new FilterOption(x.GroupId!.Value, x.GroupName)));
                BrandFilterCombo.ItemsSource = brands;
                BrandFilterCombo.SelectedIndex = 0;
                _filtersReady = true;
            }

            SummaryText.Text = $"动销商品 {_report.TotalSkuCount} 款    净收入 ¥{_report.TotalNetSales:N2}    成本 ¥{_report.TotalCost:N2}    总毛利 ¥{_report.TotalProfit:N2}（综合毛利率 {_report.OverallMarginPercent:0.##}%）";
            var warnings = new List<string>();
            if (_report.MissingCostSkuCount > 0) warnings.Add($"缺失成本 {_report.MissingCostSkuCount} 款");
            if (_report.NegativeProfitSkuCount > 0) warnings.Add($"负毛利 {_report.NegativeProfitSkuCount} 款");
            WarningSummaryText.Text = warnings.Count > 0 ? "异常提醒：" + string.Join(" · ", warnings) : string.Empty;

            // Tab 1: 全部明细
            AllProductsGrid.ItemsSource = _report.PagedItems;
            Pager.Update(_currentPage, _pageSize, _report.FilteredSkuCount);

            // Tab 2: 分类 / 品牌汇总
            GroupSummaryGrid.ItemsSource = _groupByBrand ? _report.BrandSummaries : _report.CategorySummaries;

            // Tab 3: Top 50 排行
            var top50 = _report.Top50Ranking;
            RankingGrid.ItemsSource = top50;
            BarsHeaderText.Text = $"毛利贡献 Top 50 可视化排行（共 {top50.Count} 款）";
            TableHeaderText.Text = $"商品毛利贡献明细表（Top 50 · 当前共 {top50.Count} 款）";

            var maxProfit = top50.Select(x => x.Profit).DefaultIfEmpty(0m).Max();
            if (maxProfit <= 0m) maxProfit = 1m;
            var successBrush = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            var dangerBrush = (System.Windows.Media.Brush)FindResource("DangerBrush");
            TopBarsList.ItemsSource = top50.Select(x => new ProfitBarRow
            {
                Name = $"{x.Rank}. {x.GoodsName}",
                ProfitText = $"¥{x.Profit:N2}",
                ProfitBrush = x.Profit < 0m ? dangerBrush : successBrush,
                Percent = (double)Math.Max(0m, Math.Min(100m, x.Profit / maxProfit * 100m))
            }).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载商品利润报表失败：{ex.Message}");
        }
    }

    private void SetQuickButtonActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        Btn7Days.Style = ReferenceEquals(active, Btn7Days) ? soft : outline;
        Btn30Days.Style = ReferenceEquals(active, Btn30Days) ? soft : outline;
        Btn90Days.Style = ReferenceEquals(active, Btn90Days) ? soft : outline;
        BtnAll.Style = ReferenceEquals(active, BtnAll) ? soft : outline;
    }

    private void On7DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn7Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _currentPage = 1; _ = LoadAsync(refreshFilterOptions: true); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn30Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _currentPage = 1; _ = LoadAsync(refreshFilterOptions: true); }
    private void On90DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn90Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-89); EndDatePicker.SelectedDate = DateTime.Today; _currentPage = 1; _ = LoadAsync(refreshFilterOptions: true); }
    private void OnAllClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(BtnAll); StartDatePicker.SelectedDate = new DateTime(2000, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _currentPage = 1; _ = LoadAsync(refreshFilterOptions: true); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(null); _currentPage = 1; _ = LoadAsync(refreshFilterOptions: true); }
    private void OnDetailSearchClick(object sender, RoutedEventArgs e) { _currentPage = 1; _ = LoadAsync(); }
    private void OnDetailFilterChanged(object sender, SelectionChangedEventArgs e) { if (_filtersReady && IsLoaded) { _currentPage = 1; _ = LoadAsync(); } }

    private void OnGroupByCategoryClick(object sender, RoutedEventArgs e)
    {
        _groupByBrand = false;
        BtnGroupCategory.Style = (Style)FindResource("SoftPrimaryButton");
        BtnGroupBrand.Style = (Style)FindResource("OutlineButton");
        if (_report is not null) GroupSummaryGrid.ItemsSource = _report.CategorySummaries;
    }

    private void OnGroupByBrandClick(object sender, RoutedEventArgs e)
    {
        _groupByBrand = true;
        BtnGroupBrand.Style = (Style)FindResource("SoftPrimaryButton");
        BtnGroupCategory.Style = (Style)FindResource("OutlineButton");
        if (_report is not null) GroupSummaryGrid.ItemsSource = _report.BrandSummaries;
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var dlg = new SaveFileDialog
        {
            Title = "导出商品利润报表",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"商品利润报表_{start:yyyyMMdd}_{end:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            ProductProfitReportDto full;
            using (_session.BeginAdminScope())
            {
                full = await _finance.GetProductProfitReportAsync(start, end, page: 1, pageSize: 200);
            }

            var headers = new[] { "排名", "商品名称", "条码", "分类", "品牌", "净销量", "净收入", "销售成本", "毛利润", "毛利率(%)", "利润贡献占比(%)" };
            var rows = full.PagedItems.Select(x => (IReadOnlyList<string>)new[]
            {
                x.Rank.ToString(), x.GoodsName, x.GoodsBarcode, x.CategoryName, x.BrandName,
                x.NetQuantity.ToString("0.##"), x.NetSales.ToString("0.00"), x.Cost.ToString("0.00"),
                x.Profit.ToString("0.00"), x.MarginPercent.ToString("0.00"), x.ContributionPercent.ToString("0.00")
            }).ToList();
            XlsxExport.Write(dlg.FileName, "商品利润明细", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private sealed record FilterOption(long Id, string Name);

    private sealed class ProfitBarRow
    {
        public string Name { get; init; } = string.Empty;
        public string ProfitText { get; init; } = string.Empty;
        public System.Windows.Media.Brush ProfitBrush { get; init; } = System.Windows.Media.Brushes.SeaGreen;
        public double Percent { get; init; }
    }
}
