using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Admin.Pages;

public partial class OperatingProfitPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private readonly Action<string>? _navigateToKey;
    private OperatingProfitReportDto? _report;

    public OperatingProfitPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        Action<string>? navigateToKey = null)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        _navigateToKey = navigateToKey;
        StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        EndDatePicker.SelectedDate = DateTime.Today;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyOperatingProfit;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;

        try
        {
            using (_session.BeginAdminScope())
            {
                _report = await _finance.GetOperatingProfitReportAsync(start, end);
            }

            CompareHintText.Text = $"本期：{_report.StartDate:yyyy-MM-dd} ~ {_report.EndDate:yyyy-MM-dd}    对比上期：{_report.PrevStartDate:yyyy-MM-dd} ~ {_report.PrevEndDate:yyyy-MM-dd}";
            KpiOpProfitText.Text = $"¥{_report.OperatingProfit:N2}";
            KpiOpMarginText.Text = $"{_report.OperatingProfitMarginPercent:0.##}%";
            KpiPrevOpProfitText.Text = $"¥{_report.PrevOperatingProfit:N2}";
            if (_report.OperatingProfitMoMPercent.HasValue)
            {
                var v = _report.OperatingProfitMoMPercent.Value;
                KpiMoMText.Text = v >= 0m ? $"+{v:0.##}%" : $"{v:0.##}%";
                KpiMoMText.Foreground = v >= 0m
                    ? (Brush)FindResource("SuccessBrush")
                    : (Brush)FindResource("DangerBrush");
            }
            else
            {
                KpiMoMText.Text = "—";
                KpiMoMText.Foreground = (Brush)FindResource("TextMutedBrush");
            }

            // 完整性提示
            var notices = new List<string>();
            if (!_report.HasOperatingExpenseRecorded)
                notices.Add("本期尚未登记经营费用，以下经营利润暂未扣减房租、人工等日常支出，切勿直接视作实际净利润");
            if (_report.MissingCostItemCount > 0)
                notices.Add($"本期含 {_report.MissingCostItemCount} 条缺失成本销售明细");
            if (notices.Count > 0)
            {
                IntegrityText.Text = "数据完整性提醒：" + string.Join("；", notices) + "。";
                JumpLedgerBtn.Visibility = _navigateToKey is not null ? Visibility.Visible : Visibility.Collapsed;
                IntegrityBanner.Visibility = Visibility.Visible;
            }
            else
            {
                IntegrityBanner.Visibility = Visibility.Collapsed;
            }

            // 构建标准损益表行
            var primaryBrush = (Brush)FindResource("TextPrimaryBrush");
            var mutedBrush = (Brush)FindResource("TextSecondaryBrush");
            var accentBrush = (Brush)FindResource("BrandPrimaryBrush");
            var successBrush = (Brush)FindResource("SuccessBrush");

            var rows = new List<StatementRow>
            {
                new("一、销售净收入", $"¥{_report.SalesNetRevenue:N2}", $"¥{_report.PrevSalesNetRevenue:N2}", FontWeights.SemiBold, primaryBrush),
                new("　减：销售成本", $"¥{_report.SalesCost:N2}", $"¥{_report.PrevSalesCost:N2}", FontWeights.Normal, mutedBrush),
                new("二、销售毛利润", $"¥{_report.SalesGrossProfit:N2}", $"¥{_report.PrevSalesGrossProfit:N2}", FontWeights.Bold, successBrush),
                new("　加：其他经营收入", $"¥{_report.OtherOperatingIncome:N2}", $"¥{_report.PrevOtherOperatingIncome:N2}", FontWeights.SemiBold, primaryBrush)
            };
            foreach (var inc in _report.IncomeCategories)
            {
                rows.Add(new($"　　{inc.CategoryName}", $"¥{inc.CurrentAmount:N2}", $"¥{inc.PreviousAmount:N2}", FontWeights.Normal, mutedBrush));
            }

            rows.Add(new("　减：经营费用", $"¥{_report.OperatingExpense:N2}", $"¥{_report.PrevOperatingExpense:N2}", FontWeights.SemiBold, primaryBrush));
            foreach (var exp in _report.ExpenseCategories)
            {
                rows.Add(new($"　　{exp.CategoryName}", $"¥{exp.CurrentAmount:N2}", $"¥{exp.PreviousAmount:N2}", FontWeights.Normal, mutedBrush));
            }

            rows.Add(new("　减：库存净损失（报损及盘盈盘亏）", $"¥{_report.InventoryNetLoss:N2}", $"¥{_report.PrevInventoryNetLoss:N2}", FontWeights.Normal, mutedBrush));
            rows.Add(new("三、经营利润", $"¥{_report.OperatingProfit:N2}", $"¥{_report.PrevOperatingProfit:N2}", FontWeights.Bold, accentBrush));

            StatementGrid.ItemsSource = rows;

            // 右侧费用构成占比
            var expBars = _report.ExpenseCategories
                .Where(x => x.CurrentAmount > 0m)
                .Select(x => new ExpenseBarRow(x.CategoryName, $"¥{x.CurrentAmount:N2}（{x.SharePercent:0.#}%）", (double)x.SharePercent))
                .ToList();
            ExpenseBarsList.ItemsSource = expBars;
            EmptyExpenseText.Visibility = expBars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"核算经营利润失败：{ex.Message}");
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出经营利润报表",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"经营利润报表_{_report.StartDate:yyyyMMdd}_{_report.EndDate:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "损益项目", "本期金额", "上期金额" };
            var rows = new List<IReadOnlyList<string>>
            {
                new[] { "一、销售净收入", _report.SalesNetRevenue.ToString("0.00"), _report.PrevSalesNetRevenue.ToString("0.00") },
                new[] { "减：销售成本", _report.SalesCost.ToString("0.00"), _report.PrevSalesCost.ToString("0.00") },
                new[] { "二、销售毛利润", _report.SalesGrossProfit.ToString("0.00"), _report.PrevSalesGrossProfit.ToString("0.00") },
                new[] { "加：其他经营收入", _report.OtherOperatingIncome.ToString("0.00"), _report.PrevOtherOperatingIncome.ToString("0.00") },
                new[] { "减：经营费用", _report.OperatingExpense.ToString("0.00"), _report.PrevOperatingExpense.ToString("0.00") }
            };
            foreach (var exp in _report.ExpenseCategories)
                rows.Add([$"  {exp.CategoryName}", exp.CurrentAmount.ToString("0.00"), exp.PreviousAmount.ToString("0.00")]);
            rows.Add(["减：库存净损失", _report.InventoryNetLoss.ToString("0.00"), _report.PrevInventoryNetLoss.ToString("0.00")]);
            rows.Add(["三、经营利润", _report.OperatingProfit.ToString("0.00"), _report.PrevOperatingProfit.ToString("0.00")]);
            rows.Add(["经营利润率(%)", _report.OperatingProfitMarginPercent.ToString("0.00"), ""]);

            XlsxExport.Write(dlg.FileName, "经营利润报表", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private void SetQuickActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        foreach (var b in new[] { BtnMonth, BtnPrevMonth, BtnQuarter, BtnYear })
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
    private void OnQuarterClick(object sender, RoutedEventArgs e)
    {
        SetQuickActive(BtnQuarter);
        var qMonth = ((DateTime.Today.Month - 1) / 3) * 3 + 1;
        StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, qMonth, 1);
        EndDatePicker.SelectedDate = DateTime.Today;
        _ = LoadAsync();
    }
    private void OnYearClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnYear); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickActive(null); _ = LoadAsync(); }
    private void OnJumpLedgerClick(object sender, RoutedEventArgs e) => _navigateToKey?.Invoke(AdminMenuTreeBuilder.KeyOperatingLedger);

    private sealed record StatementRow(string ItemName, string CurrentText, string PreviousText, FontWeight RowWeight, Brush RowBrush);
    private sealed record ExpenseBarRow(string CategoryName, string SummaryText, double SharePercent);
}
