using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PayChannelAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;
    private FundFlowAnalysisDto? _data;

    private static readonly Color[] Palette =
    [
        Color.FromRgb(91, 106, 208),
        Color.FromRgb(16, 185, 129),
        Color.FromRgb(245, 158, 11),
        Color.FromRgb(124, 92, 191),
        Color.FromRgb(239, 68, 68),
        Color.FromRgb(14, 165, 233)
    ];

    public PayChannelAnalysisPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6);
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyPayChannelAnalysis;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-6);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        var bizType = (BizTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "ALL";

        try
        {
            using (_session.BeginAdminScope())
            {
                _data = await _finance.GetFundFlowAnalysisAsync(start, end, bizType);
            }

            // Tab 1: 外部资金流水
            ExtInflowText.Text = $"¥{_data.TotalInflow:N2}";
            ExtOutflowText.Text = $"¥{_data.TotalOutflow:N2}";
            ExtNetText.Text = $"¥{_data.NetInflow:N2}";
            ExternalFlowGrid.ItemsSource = _data.ExternalFlows;

            // Tab 2: 销售支付构成
            SalesPayTotalText.Text = $"销售支付合计：¥{_data.SalesPaymentTotal:N2}";
            ChannelGrid.ItemsSource = _data.SalesPaymentChannels;
            ChannelBarsList.ItemsSource = _data.SalesPaymentChannels.Select((c, i) => new ChannelBarRow
            {
                ChannelName = c.ChannelName,
                SummaryText = $"¥{c.Amount:N2}（{c.SharePercent:0.#}%）",
                SharePercent = (double)c.SharePercent,
                BarBrush = new SolidColorBrush(Palette[i % Palette.Length])
            }).ToList();

            PromoCouponText.Text = $"¥{_data.MemberCouponDeduct:N2}";
            PromoWaivedText.Text = $"¥{_data.WaivedCouponAmount:N2}";
            PromoVoucherText.Text = $"¥{_data.VoucherDeduct:N2}";
            PromoManualText.Text = $"¥{_data.ManualDiscount:N2}";

            DrawTrend();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载资金流水分析失败：{ex.Message}");
        }
    }

    private void DrawTrend()
    {
        DailyTrendCanvas.Children.Clear();
        if (_data is null || _data.DailyTrend.Count == 0) return;

        var w = DailyTrendCanvas.ActualWidth;
        var h = DailyTrendCanvas.ActualHeight;
        if (w < 100 || h < 80) return;

        const double padL = 54, padR = 14, padT = 12, padB = 26;
        var pw = w - padL - padR;
        var ph = h - padT - padB;
        var pts = _data.DailyTrend;
        var maxV = pts.SelectMany(p => new[] { p.TotalInflow, p.ScanPay, p.CashPay }).DefaultIfEmpty(100m).Max();
        if (maxV <= 0m) maxV = 100m;

        for (var i = 0; i <= 4; i++)
        {
            var y = padT + ph * i / 4.0;
            DailyTrendCanvas.Children.Add(new Line { X1 = padL, X2 = padL + pw, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(235, 238, 246)), StrokeThickness = 1 });
            var val = maxV * (4 - i) / 4m;
            var lbl = new TextBlock { Text = val >= 1000m ? $"¥{val / 1000m:0.#}K" : $"¥{val:0}", FontSize = 10, Foreground = Brushes.Gray };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, y - 7);
            DailyTrendCanvas.Children.Add(lbl);
        }

        var step = pts.Count > 1 ? pw / (pts.Count - 1) : 0;
        var labelInterval = Math.Max(1, pts.Count / 7);

        void AddLine(Func<DailyFinancePointDto, decimal> selector, Color color, double thickness)
        {
            var poly = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < pts.Count; i++)
            {
                var x = pts.Count == 1 ? padL + pw / 2 : padL + step * i;
                var y = padT + ph * (1.0 - (double)(Math.Max(0m, selector(pts[i])) / maxV));
                poly.Points.Add(new Point(x, y));
            }
            DailyTrendCanvas.Children.Add(poly);
        }

        AddLine(p => p.TotalInflow, Color.FromRgb(91, 106, 208), 2.5);
        AddLine(p => p.ScanPay, Color.FromRgb(16, 185, 129), 2.0);
        AddLine(p => p.CashPay, Color.FromRgb(245, 158, 11), 2.0);

        for (var i = 0; i < pts.Count; i++)
        {
            if (i % labelInterval != 0 && i != pts.Count - 1) continue;
            var x = pts.Count == 1 ? padL + pw / 2 : padL + step * i;
            var lbl = new TextBlock { Text = pts[i].DateLabel, FontSize = 10, Foreground = Brushes.Gray };
            Canvas.SetLeft(lbl, x - 16);
            Canvas.SetTop(lbl, padT + ph + 6);
            DailyTrendCanvas.Children.Add(lbl);
        }
    }

    private void SetQuickActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        Btn7Days.Style = ReferenceEquals(active, Btn7Days) ? soft : outline;
        Btn30Days.Style = ReferenceEquals(active, Btn30Days) ? soft : outline;
        BtnThisMonth.Style = ReferenceEquals(active, BtnThisMonth) ? soft : outline;
    }

    private void On7DaysClick(object sender, RoutedEventArgs e) { SetQuickActive(Btn7Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { SetQuickActive(Btn30Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnThisMonthClick(object sender, RoutedEventArgs e) { SetQuickActive(BtnThisMonth); StartDatePicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickActive(null); _ = LoadAsync(); }
    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawTrend();

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_data is null || _data.ExternalFlows.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前区间暂无外部资金流水可导出。");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出资金流水分析",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"资金流水分析_{_data.StartDate:yyyyMMdd}_{_data.EndDate:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var headers = new[] { "资金来源", "业务类型", "笔数", "流入金额", "流出金额", "净流入" };
            var rows = _data.ExternalFlows.Select(r => (IReadOnlyList<string>)new[]
            {
                r.SourceName, r.BizType, r.Count.ToString(),
                r.InflowAmount.ToString("0.00"), r.OutflowAmount.ToString("0.00"), r.NetAmount.ToString("0.00")
            }).ToList();
            rows.Add(["合计", "", _data.ExternalFlows.Sum(x => x.Count).ToString(),
                _data.TotalInflow.ToString("0.00"), _data.TotalOutflow.ToString("0.00"), _data.NetInflow.ToString("0.00")]);
            XlsxExport.Write(dlg.FileName, "外部资金流水", headers, rows);
            FeedbackBar.Show(FeedbackLevel.Success, $"已导出至：{dlg.FileName}");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private sealed class ChannelBarRow
    {
        public string ChannelName { get; init; } = string.Empty;
        public string SummaryText { get; init; } = string.Empty;
        public double SharePercent { get; init; }
        public Brush BarBrush { get; init; } = Brushes.SteelBlue;
    }
}
