using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PerformanceReportPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private PerformanceReportDto? _report;

    public PerformanceReportPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyPerformanceReport;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var dim = (DimensionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "DAILY";

        GridStateOverlay.ShowLoading("正在汇总经营业绩...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _report = await _finance.GetPerformanceReportAsync(start, end, dim);
            }

            ReportGrid.ItemsSource = _report.Rows;
            SummaryOrdersText.Text = $"结单：{_report.TotalOrders} 笔";
            SummarySalesText.Text = $"净销售：¥{_report.TotalNetSales:N2}";
            SummaryCostText.Text = $"成本：¥{_report.TotalCost:N2}";
            SummaryProfitText.Text = $"毛利：¥{_report.TotalGrossProfit:N2}";
            SummaryMarginText.Text = $"综合毛利率：{_report.OverallMarginPercent:0.#}%";

            if (_report.Rows.Count == 0)
                GridStateOverlay.ShowEmpty("暂无业绩记录", "所选日期范围内没有已支付订单。");
            else
                GridStateOverlay.Hide();
        }
        catch (Exception ex)
        {
            GridStateOverlay.ShowError("汇总失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void OnDimensionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_report is null || _report.Rows.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前无业绩数据可导出。");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出经营业绩汇总报表",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"经营业绩汇总_{_report.Dimension}_{DateTime.Now:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "统计周期", "结单笔数", "吊牌应收", "净销售额", "商品成本", "毛利润", "毛利率(%)" };
            var rows = _report.Rows.Select(r => (IReadOnlyList<string>)new[]
            {
                r.Period, r.OrderCount.ToString(), r.ReceivableAmount.ToString("0.00"),
                r.NetSalesAmount.ToString("0.00"), r.CostAmount.ToString("0.00"),
                r.GrossProfit.ToString("0.00"), r.ProfitMarginPercent.ToString("0.0")
            }).ToList();
            rows.Add(["合计", _report.TotalOrders.ToString(), _report.TotalReceivable.ToString("0.00"),
                _report.TotalNetSales.ToString("0.00"), _report.TotalCost.ToString("0.00"),
                _report.TotalGrossProfit.ToString("0.00"), _report.OverallMarginPercent.ToString("0.0")]);

            XlsxExport.Write(dlg.FileName, "经营业绩汇总", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"报表已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }
}
