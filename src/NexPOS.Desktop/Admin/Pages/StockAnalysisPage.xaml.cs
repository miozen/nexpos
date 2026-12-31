using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.4 进销存分析报表工作区页（1:1 复刻 StockAnalysisReportVO，支持按日期范围统计与 Excel 导出）。
/// </summary>
public partial class StockAnalysisPage : UserControl, IAdminPage
{
    private readonly InventoryManagementService _inventoryService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private StockAnalysisReportView _report = new([], 0, 0, 0, 0, 0, 0, 0m);
    private int _currentPage = 1;
    private int _pageSize = 50;

    public StockAnalysisPage(
        InventoryManagementService inventoryService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _inventoryService = inventoryService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = LoadAsync(); };
        KeywordBox.Cleared += () => { _currentPage = 1; _ = LoadAsync(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyStockAnalysis;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new StockAnalysisPageState(
            KeywordBox.Text.Trim(),
            StartDatePicker.SelectedDate,
            EndDatePicker.SelectedDate,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<StockAnalysisPageState>(PageKey);
        if (saved is null)
        {
            StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
            EndDatePicker.SelectedDate = DateTime.Today;
            return;
        }

        KeywordBox.Text = saved.Keyword;
        StartDatePicker.SelectedDate = saved.StartDate;
        EndDatePicker.SelectedDate = saved.EndDate;
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在汇总进销存分析报表...");
        try
        {
            var query = new StockAnalysisQuery(
                StartDatePicker.SelectedDate,
                EndDatePicker.SelectedDate?.Date.AddDays(1).AddTicks(-1),
                string.IsNullOrWhiteSpace(KeywordBox.Text) ? null : KeywordBox.Text.Trim());
            using (_session.BeginAdminScope())
            {
                _report = await _inventoryService.GetStockAnalysisReportAsync(query);
            }

            KpiInboundText.Text = _report.TotalInbound > 0 ? $"+{_report.TotalInbound}" : "0";
            KpiSaleText.Text = _report.TotalSale > 0 ? $"-{_report.TotalSale}" : "0";
            KpiNetText.Text = $"{(_report.TotalNetChange > 0 ? "+" : string.Empty)}{_report.TotalNetChange} 件";
            KpiLossText.Text = $"¥{_report.TotalLossAmount:N2}";

            BindPage();
        }
        catch (BusinessException ex)
        {
            ReportGrid.ItemsSource = Array.Empty<StockAnalysisRowView>();
            GridStateOverlay.ShowError("无法加载进销存报表", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            ReportGrid.ItemsSource = Array.Empty<StockAnalysisRowView>();
            GridStateOverlay.ShowError("加载进销存报表失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindPage()
    {
        var total = _report.Rows.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = _report.Rows
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new StockAnalysisRowView(x))
            .ToList();

        ReportGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无进销存变动记录", "所选日期范围内未发生库存变动。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindPage();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        _ = LoadAsync();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_report.Rows.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前无可导出的报表数据。", autoHide: true);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出进销存分析报表",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"进销存分析报表_{DateTime.Now:yyyyMMddHHmmss}.xlsx",
            AddExtension = true
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "商品名称", "条码", "采购入库", "销售退货", "销售出库", "报损出库", "盘点盈亏", "净变动", "进价", "损耗金额" };
            var rows = _report.Rows.Select(r => (IReadOnlyList<string>)
            [
                r.GoodsName, r.GoodsBarcode, r.InboundQty.ToString(), r.ReturnQty.ToString(),
                r.SaleQty.ToString(), r.ScrapQty.ToString(), r.CheckQty.ToString(),
                r.NetChangeQty.ToString(), r.PurchasePrice.ToString("0.00"), r.LossAmount.ToString("0.00")
            ]).ToList();
            XlsxExport.Write(dlg.FileName, "进销存分析", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, "进销存分析报表导出成功。", autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }
}
