using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class FinanceTodayPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private readonly Action<string>? _navigateToKey;
    private FinanceOverviewDto? _data;

    public FinanceTodayPage(
        FinanceAnalyticsService finance,
        CurrentUserSession session,
        Action<string>? navigateToKey = null)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        _navigateToKey = navigateToKey;
        StartDatePicker.SelectedDate = DateTime.Today;
        EndDatePicker.SelectedDate = DateTime.Today;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyFinanceToday;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today;
        var end = EndDatePicker.SelectedDate ?? start;
        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetFinanceOverviewAsync(start, end);
            }

            // 1. 销售与利润
            KpiSalesNetText.Text = $"¥{_data.SalesNetRevenue:N2}";
            KpiSalesCostText.Text = $"¥{_data.SalesCost:N2}";
            KpiGrossProfitText.Text = $"¥{_data.SalesGrossProfit:N2}";
            KpiGrossMarginText.Text = $"{_data.SalesGrossMarginPercent:0.##}%";
            KpiOpExpenseText.Text = $"¥{_data.OperatingExpense:N2}";
            KpiOpProfitText.Text = $"¥{_data.OperatingProfit:N2}";

            // 2. 资金与会员资产
            KpiExtInflowText.Text = $"¥{_data.ExternalInflow:N2}";
            KpiExtRefundText.Text = $"¥{_data.ExternalRefund:N2}";
            KpiExtNetText.Text = $"¥{_data.ExternalNetInflow:N2}";
            KpiBalanceLabel.Text = _data.IsEndingBalanceHistorical ? "期末储值余额（历史推算）" : "期末储值余额（当前实时）";
            KpiDebtText.Text = $"¥{_data.EndingMemberBalance:N2}";
            KpiRechargeText.Text = _data.EquityPackageAmount > 0m
                ? $"¥{_data.RechargeAmount:N2}（含权益包¥{_data.EquityPackageAmount:N0}）"
                : $"¥{_data.RechargeAmount:N2}";
            KpiBalanceConsumeText.Text = $"¥{_data.BalanceConsumeAmount:N2}";

            // 3. 销售收入核算等式
            EqTotalText.Text = $"¥{_data.TotalAmount:N2}";
            EqCouponText.Text = $"¥{_data.ActualCouponDeduct:N2}";
            EqWaivedText.Text = $"¥{_data.WaivedCouponAmount:N2}";
            EqVoucherText.Text = $"¥{_data.VoucherAmount:N2}";
            EqManualText.Text = $"¥{_data.ManualDiscountAmount:N2}";
            EqPayText.Text = $"¥{_data.PayAmount:N2}";
            EqRefundText.Text = $"¥{_data.RefundAmount:N2}";
            EqNetText.Text = $"¥{_data.SalesNetRevenue:N2}";

            // 4. 完整性提示
            var notices = new List<string>();
            if (_data.MissingCostItemCount > 0)
            {
                notices.Add($"当前区间含 {_data.MissingCostItemCount} 条缺失成本明细（暂按 ¥0 计入成本，毛利可能偏高）");
            }
            if (!_data.HasOperatingExpenseRecorded)
            {
                notices.Add("当前区间尚未登记经营费用，经营利润暂未扣减房租/人工等日常费用");
            }

            if (notices.Count > 0)
            {
                IntegrityText.Text = "数据完整性提示：" + string.Join("；", notices) + "。";
                JumpAuditBtn.Visibility = _data.MissingCostItemCount > 0 && _navigateToKey is not null ? Visibility.Visible : Visibility.Collapsed;
                JumpLedgerBtn.Visibility = !_data.HasOperatingExpenseRecorded && _navigateToKey is not null ? Visibility.Visible : Visibility.Collapsed;
                IntegrityBanner.Visibility = Visibility.Visible;
            }
            else
            {
                IntegrityBanner.Visibility = Visibility.Collapsed;
            }

            ChannelsGrid.ItemsSource = _data.PayBreakdown;
            DrawTrend();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载财务总览失败：{ex.Message}");
        }
    }

    private void DrawTrend()
    {
        TrendCanvas.Children.Clear();
        if (_data is null || _data.TrendSeries.Count == 0) return;

        var w = TrendCanvas.ActualWidth;
        var h = TrendCanvas.ActualHeight;
        if (w < 100 || h < 80) return;

        const double padL = 56, padR = 16, padT = 14, padB = 26;
        var pw = w - padL - padR;
        var ph = h - padT - padB;
        var pts = _data.TrendSeries;
        var maxV = pts.SelectMany(p => new[] { p.NetSales, p.GrossProfit }).DefaultIfEmpty(100m).Max();
        if (maxV <= 0m) maxV = 100m;

        for (var i = 0; i <= 4; i++)
        {
            var y = padT + ph * i / 4.0;
            TrendCanvas.Children.Add(new Line { X1 = padL, X2 = padL + pw, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(235, 238, 246)), StrokeThickness = 1 });
            var val = maxV * (4 - i) / 4m;
            var lbl = new TextBlock { Text = val >= 1000m ? $"¥{val / 1000m:0.#}K" : $"¥{val:0}", FontSize = 10, Foreground = Brushes.Gray };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y - 7);
            TrendCanvas.Children.Add(lbl);
        }

        var step = pts.Count > 1 ? pw / (pts.Count - 1) : 0;
        var labelInterval = Math.Max(1, pts.Count / 8);

        void AddLine(Func<DailyFinancePointDto, decimal> selector, Color color, double thickness)
        {
            var poly = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < pts.Count; i++)
            {
                var x = pts.Count == 1 ? padL + pw / 2 : padL + step * i;
                var v = Math.Max(0m, selector(pts[i]));
                var y = padT + ph * (1.0 - (double)(v / maxV));
                poly.Points.Add(new Point(x, y));
                if (pts.Count <= 31)
                {
                    var dot = new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(color) };
                    Canvas.SetLeft(dot, x - 3);
                    Canvas.SetTop(dot, y - 3);
                    TrendCanvas.Children.Add(dot);
                }
            }
            TrendCanvas.Children.Add(poly);
        }

        AddLine(p => p.NetSales, Color.FromRgb(91, 106, 208), 2.5);
        AddLine(p => p.GrossProfit, Color.FromRgb(16, 185, 129), 2.2);

        for (var i = 0; i < pts.Count; i++)
        {
            if (i % labelInterval != 0 && i != pts.Count - 1) continue;
            var x = pts.Count == 1 ? padL + pw / 2 : padL + step * i;
            var lbl = new TextBlock { Text = pts[i].DateLabel, FontSize = 10, Foreground = Brushes.Gray };
            Canvas.SetLeft(lbl, x - 16);
            Canvas.SetTop(lbl, padT + ph + 6);
            TrendCanvas.Children.Add(lbl);
        }
    }

    private void SetQuickActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        foreach (var b in new[] { BtnToday, BtnYesterday, BtnWeek, BtnMonth, BtnPrevMonth, BtnYear })
        {
            b.Style = ReferenceEquals(b, active) ? soft : outline;
        }
    }

    private void ApplyRange(Button? active, DateTime start, DateTime end)
    {
        SetQuickActive(active);
        StartDatePicker.SelectedDate = start;
        EndDatePicker.SelectedDate = end;
        _ = LoadAsync();
    }

    private void OnTodayClick(object sender, RoutedEventArgs e) => ApplyRange(BtnToday, DateTime.Today, DateTime.Today);
    private void OnYesterdayClick(object sender, RoutedEventArgs e) { var y = DateTime.Today.AddDays(-1); ApplyRange(BtnYesterday, y, y); }
    private void OnWeekClick(object sender, RoutedEventArgs e)
    {
        var dow = DateTime.Today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)DateTime.Today.DayOfWeek;
        ApplyRange(BtnWeek, DateTime.Today.AddDays(-(dow - 1)), DateTime.Today);
    }
    private void OnMonthClick(object sender, RoutedEventArgs e) => ApplyRange(BtnMonth, new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), DateTime.Today);
    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        var last = new DateTime(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month));
        ApplyRange(BtnPrevMonth, first, last);
    }
    private void OnYearClick(object sender, RoutedEventArgs e) => ApplyRange(BtnYear, new DateTime(DateTime.Today.Year, 1, 1), DateTime.Today);
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickActive(null); _ = LoadAsync(); }
    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawTrend();
    private void OnJumpAuditClick(object sender, RoutedEventArgs e) => _navigateToKey?.Invoke(AdminMenuTreeBuilder.KeyFinanceAudit);
    private void OnJumpLedgerClick(object sender, RoutedEventArgs e) => _navigateToKey?.Invoke(AdminMenuTreeBuilder.KeyOperatingLedger);
}
