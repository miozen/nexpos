using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PerformanceReportPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private readonly OrderQueryService? _orderQuery;
    private PerformanceReportDto? _report;

    public PerformanceReportPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        OrderQueryService? orderQuery = null)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        _orderQuery = orderQuery;
        StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        EndDatePicker.SelectedDate = DateTime.Today;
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
        var start = StartDatePicker.SelectedDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var dim = (DimensionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "DAILY";

        GridStateOverlay.ShowLoading("正在核算销售利润报表...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _report = await _finance.GetPerformanceReportAsync(start, end, dim);
            }

            ReportGrid.ItemsSource = _report.Rows;
            KpiNetSalesText.Text = $"¥{_report.TotalNetSales:N2}";
            KpiCostText.Text = $"¥{_report.TotalCost:N2}";
            KpiProfitText.Text = $"¥{_report.TotalGrossProfit:N2}";
            KpiMarginText.Text = $"{_report.OverallMarginPercent:0.##}%";

            SummaryOrdersText.Text = $"有效单数：{_report.TotalOrders} 笔";
            SummarySalesText.Text = $"净收入：¥{_report.TotalNetSales:N2}";
            SummaryCostText.Text = $"成本：¥{_report.TotalCost:N2}";
            SummaryProfitText.Text = $"毛利：¥{_report.TotalGrossProfit:N2}";
            SummaryMarginText.Text = $"综合毛利率：{_report.OverallMarginPercent:0.##}%";

            if (_report.MissingCostItemCount > 0)
            {
                MissingCostText.Text = $"数据完整性提示：所选区间包含 {_report.MissingCostItemCount} 条缺失成本明细（暂按 ¥0 计入成本，毛利可能偏高），建议在「财务审计」中核查。";
                MissingCostBanner.Visibility = Visibility.Visible;
            }
            else
            {
                MissingCostBanner.Visibility = Visibility.Collapsed;
            }

            if (_report.Rows.Count == 0)
                GridStateOverlay.ShowEmpty("暂无销售利润记录", "所选日期范围内没有有效订单。");
            else
                GridStateOverlay.Hide();
        }
        catch (Exception ex)
        {
            GridStateOverlay.ShowError("汇总失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private async void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReportGrid.SelectedItem is not PerformanceReportRowDto row || row.PeriodStartDate == default)
        {
            return;
        }

        try
        {
            List<SalesOrderDrillRowDto> orders;
            using (_session.BeginAdminScope())
            {
                orders = await _finance.ListOrdersInPeriodAsync(row.PeriodStartDate, row.PeriodEndDate);
            }

            ShowPeriodDrillDialog(row.Period, orders);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载周期订单明细失败：{ex.Message}");
        }
    }

    private void ShowPeriodDrillDialog(string periodLabel, List<SalesOrderDrillRowDto> orders)
    {
        var win = new Window
        {
            Title = $"周期销售订单明细 — {periodLabel}（共 {orders.Count} 笔）",
            Width = 920,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (System.Windows.Media.Brush)FindResource("AdminBackgroundBrush")
        };

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dg = new DataGrid
        {
            Style = (Style)FindResource("AppDataGrid"),
            ItemsSource = orders,
            AutoGenerateColumns = false,
            IsReadOnly = true
        };
        dg.Columns.Add(new DataGridTextColumn { Header = "交易时间", Binding = new System.Windows.Data.Binding("PaymentTime") { StringFormat = "yyyy-MM-dd HH:mm:ss" }, Width = 145 });
        dg.Columns.Add(new DataGridTextColumn { Header = "订单号（双击查详情）", Binding = new System.Windows.Data.Binding("OrderNo"), Width = 165 });
        dg.Columns.Add(new DataGridTextColumn { Header = "会员", Binding = new System.Windows.Data.Binding("MemberName"), Width = 100 });
        dg.Columns.Add(new DataGridTextColumn { Header = "状态", Binding = new System.Windows.Data.Binding("Status"), Width = 80 });
        dg.Columns.Add(new DataGridTextColumn { Header = "操作员", Binding = new System.Windows.Data.Binding("OperatorName"), Width = 80 });
        dg.Columns.Add(new DataGridTextColumn { Header = "吊牌总额", Binding = new System.Windows.Data.Binding("TotalAmount") { StringFormat = "¥{0:N2}" }, Width = 92 });
        dg.Columns.Add(new DataGridTextColumn { Header = "净实收", Binding = new System.Windows.Data.Binding("FinalSalesAmount") { StringFormat = "¥{0:N2}" }, Width = 92 });
        dg.Columns.Add(new DataGridTextColumn { Header = "成本", Binding = new System.Windows.Data.Binding("CostAmount") { StringFormat = "¥{0:N2}" }, Width = 85 });
        dg.Columns.Add(new DataGridTextColumn { Header = "毛利", Binding = new System.Windows.Data.Binding("GrossProfit") { StringFormat = "¥{0:N2}" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        dg.MouseDoubleClick += async (_, _) =>
        {
            if (_orderQuery is null || dg.SelectedItem is not SalesOrderDrillRowDto item) return;
            try
            {
                OrderDetailView? detail;
                using (_session.BeginAdminScope())
                {
                    detail = await _orderQuery.GetDetailAsync(item.OrderNo);
                }
                if (detail is not null)
                {
                    new OrderDetailWindow(detail) { Owner = win }.ShowDialog();
                }
            }
            catch { }
        };

        Grid.SetRow(dg, 0);
        root.Children.Add(dg);

        var closeBtn = new Button
        {
            Content = "关闭",
            Style = (Style)FindResource("OutlineButton"),
            Width = 88,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            IsCancel = true
        };
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetRow(closeBtn, 1);
        root.Children.Add(closeBtn);

        win.Content = root;
        win.ShowDialog();
    }

    private void SetQuickActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        foreach (var b in new[] { BtnMonth, BtnPrevMonth, BtnYear, BtnAll })
            b.Style = ReferenceEquals(b, active) ? soft : outline;
    }

    private void OnMonthClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnMonth); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        SetQuickActive(BtnPrevMonth);
        var f = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        StartDatePicker.SelectedDate = f;
        EndDatePicker.SelectedDate = new DateTime(f.Year, f.Month, DateTime.DaysInMonth(f.Year, f.Month));
        _ = LoadAsync();
    }
    private void OnYearClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnYear); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnAllClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnAll); StartDatePicker.SelectedDate = new DateTime(2000, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnDimensionChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickActive(null); _ = LoadAsync(); }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_report is null || _report.Rows.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前无销售利润数据可导出。");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出销售利润报表",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"销售利润报表_{_report.Dimension}_{DateTime.Now:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "统计周期", "有效单数", "吊牌销售", "会员券核销", "免券让利", "活动优惠", "手工优惠", "售后退款", "销售净收入", "销售成本", "销售毛利润", "毛利率(%)" };
            var rows = _report.Rows.Select(r => (IReadOnlyList<string>)new[]
            {
                r.Period, r.OrderCount.ToString(), r.ReceivableAmount.ToString("0.00"),
                r.ActualCouponDeduct.ToString("0.00"), r.WaivedCouponAmount.ToString("0.00"),
                r.VoucherAmount.ToString("0.00"), r.ManualDiscountAmount.ToString("0.00"),
                r.RefundAmount.ToString("0.00"), r.NetSalesAmount.ToString("0.00"),
                r.CostAmount.ToString("0.00"), r.GrossProfit.ToString("0.00"), r.ProfitMarginPercent.ToString("0.00")
            }).ToList();
            rows.Add(["合计", _report.TotalOrders.ToString(), _report.TotalReceivable.ToString("0.00"),
                _report.TotalActualCouponDeduct.ToString("0.00"), _report.TotalWaivedCouponAmount.ToString("0.00"),
                _report.TotalVoucherAmount.ToString("0.00"), _report.TotalManualDiscountAmount.ToString("0.00"),
                _report.TotalRefundAmount.ToString("0.00"), _report.TotalNetSales.ToString("0.00"),
                _report.TotalCost.ToString("0.00"), _report.TotalGrossProfit.ToString("0.00"), _report.OverallMarginPercent.ToString("0.00")]);

            XlsxExport.Write(dlg.FileName, "销售利润报表", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"报表已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }
}
