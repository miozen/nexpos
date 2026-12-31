using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Inventory;

/// <summary>
/// P2.3 进销存独立菜单页。按 docs/P23_INVENTORY_MAPPING.md 1:1 复刻旧版 Vue 页面布局、列序、文案与交互；
/// 唯一获许可变更是手工改库存写 MANUAL 流水（D-024）。
/// </summary>
public partial class InventoryManagementWindow : Window
{
    private readonly InventoryManagementService _service;
    private readonly CurrentUserSession _currentUser;
    private readonly ObservableCollection<InboundRow> _inboundRows = [];
    private readonly ObservableCollection<CheckRow> _checkRows = [];
    private readonly ObservableCollection<OutboundRow> _outboundRows = [];
    private readonly DispatcherTimer _trendTimer;
    private GoodsPickView? _manualGoods;
    private string? _logBarcode;
    private string? _analysisKeyword;
    private WarningTrendView? _trend;

    public InventoryManagementWindow(InventoryManagementService service, CurrentUserSession currentUser)
    {
        InitializeComponent();
        _service = service;
        _currentUser = currentUser;

        InboundGrid.ItemsSource = _inboundRows;
        CheckGrid.ItemsSource = _checkRows;
        OutboundGrid.ItemsSource = _outboundRows;

        ConfigureSelector(InboundSelector, OnInboundGoodsSelected, OnInboundSearchRequested);
        ConfigureSelector(CheckSelector, OnCheckGoodsSelected, OnCheckSearchRequested);
        ConfigureSelector(OutboundSelector, OnOutboundGoodsSelected, OnOutboundSearchRequested);

        AnalysisStartPicker.SelectedDate = DateTime.Today.AddDays(-29);
        AnalysisEndPicker.SelectedDate = DateTime.Today;

        LogTypeCombo.ItemsSource = new[]
        {
            "销售出库 (SALE)", "售后退回 (RETURN)", "采购入库 (INBOUND)",
            "盘点校准 (CHECK)", "报损出库 (SCRAP)", "会员提货 (MEMBER_PICKUP)",
            "会员提货退回 (MEMBER_PICKUP_RETURN)", "手工调整 (MANUAL)"
        };

        _trendTimer = new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Normal, OnTrendTimerTick, Dispatcher);
        _trendTimer.Start();
        Closed += (_, _) => _trendTimer.Stop();

        Loaded += async (_, _) => await LoadAsync();
        TrendCanvas.SizeChanged += (_, _) => DrawTrendChart();
        ApplyEditPermission();
    }

    private bool CanEdit => _currentUser.HasPermission(PermissionCatalog.GoodsEdit);

    private void ApplyEditPermission()
    {
        var edit = CanEdit;
        InboundAddButton.IsEnabled = edit;
        InboundSubmitButton.IsEnabled = edit && _inboundRows.Count > 0;
        CheckLocateButton.IsEnabled = edit;
        CheckSubmitButton.IsEnabled = edit && _checkRows.Count > 0;
        OutboundLocateButton.IsEnabled = edit;
        OutboundSubmitButton.IsEnabled = edit && _outboundRows.Count > 0;
        ManualSubmitButton.IsEnabled = edit;
    }

    private void ConfigureSelector(
        SmartGoodsSelector selector,
        EventHandler<GoodsPickView> onSelected,
        EventHandler<string> onSearchRequested)
    {
        selector.SearchAsync = SearchGoodsAsync;
        selector.GoodsSelected += onSelected;
        selector.SearchRequested += onSearchRequested;
        selector.Notification += (_, message) => StatusText.Text = message;
    }

    private async Task<IReadOnlyList<GoodsPickView>> SearchGoodsAsync(string keyword, CancellationToken ct)
        => await _service.SearchGoodsAsync(keyword, ct);

    private async Task LoadAsync()
    {
        ApplyEditPermission();
        try
        {
            await QueryLogsAsync();
            await QueryAnalysisAsync();
            await LoadTurnoverAsync();
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private async Task RunAsync(Func<Task> action, string successMessage)
    {
        try
        {
            await action();
            StatusText.Text = successMessage;
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"操作失败：{ex.Message}";
        }
        finally
        {
            ApplyEditPermission();
        }
    }

    private static void Reindex<T>(IList<T> rows) where T : ObservableRow
    {
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Index = i + 1;
        }
    }

    private static bool Confirm(string title, string message, string ok, string cancel, bool danger = false, Window? owner = null)
    {
        var dialog = new InventoryConfirmWindow(title, message, ok, cancel, danger) { Owner = owner };
        return dialog.ShowDialog() == true;
    }

    // ---------- 入库 ----------

    private async void OnInboundGoodsSelected(object? sender, GoodsPickView goods)
    {
        var existing = _inboundRows.FirstOrDefault(x => x.GoodsId == goods.Id || x.Barcode == goods.Barcode);
        if (existing is not null)
        {
            existing.Qty += 1;
        }
        else
        {
            _inboundRows.Add(new InboundRow(goods));
        }
        InboundSelector.Reset();
        RefreshInboundTotals();
        ApplyEditPermission();
        await Task.CompletedTask;
    }

    private async void OnInboundSearchRequested(object? sender, string keyword)
    {
        var matches = await SearchGoodsAsync(keyword, CancellationToken.None);
        if (matches.Count == 1)
        {
            OnInboundGoodsSelected(sender, matches[0]);
            return;
        }
        StatusText.Text = matches.Count == 0
            ? string.Format(InventoryUiText.InboundNotFound, keyword)
            : InventoryUiText.MultipleMatches;
        InboundSelector.Reset();
    }

    private void OnInboundAddClick(object sender, RoutedEventArgs e)
        => OnInboundSearchRequested(sender, InboundSelector.Text.Trim());

    private void OnRemoveInboundClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is InboundRow row)
        {
            _inboundRows.Remove(row);
            RefreshInboundTotals();
            ApplyEditPermission();
        }
    }

    private void RefreshInboundTotals()
    {
        Reindex(_inboundRows);
        InboundTotalQtyText.Text = _inboundRows.Sum(x => x.Qty).ToString();
        InboundTotalAmountText.Text = $"￥{_inboundRows.Sum(x => x.SubTotal):N2}";
    }

    private async void OnSubmitInboundClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _inboundRows.Count == 0)
        {
            return;
        }

        var rows = _inboundRows.ToList();
        if (rows.Any(x => x.Price <= 0m) && !Confirm(
                InventoryUiText.InboundZeroTitle, InventoryUiText.InboundZeroPrice,
                InventoryUiText.InboundZeroConfirm, InventoryUiText.InboundZeroCancel, danger: true, owner: this))
        {
            return;
        }

        var lines = rows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, x.Price)).ToList();
        await RunAsync(() => _service.InboundAsync(new CreateInboundRequest(lines, InboundRemarkBox.Text)),
            InventoryUiText.InboundSuccess);
        _inboundRows.Clear();
        InboundRemarkBox.Clear();
        InboundSelector.Reset();
        RefreshInboundTotals();
        await QueryLogsAsync();
    }

    // ---------- 盘点 ----------

    private async void OnCheckGoodsSelected(object? sender, GoodsPickView goods)
    {
        if (_checkRows.Any(x => x.GoodsId == goods.Id || x.Barcode == goods.Barcode))
        {
            StatusText.Text = InventoryUiText.CheckDuplicate;
        }
        else
        {
            _checkRows.Insert(0, new CheckRow(goods));
        }
        CheckSelector.Reset();
        Reindex(_checkRows);
        CheckTotalCountText.Text = _checkRows.Count.ToString();
        ApplyEditPermission();
        await Task.CompletedTask;
    }

    private async void OnCheckSearchRequested(object? sender, string keyword)
    {
        var matches = await SearchGoodsAsync(keyword, CancellationToken.None);
        if (matches.Count == 1)
        {
            OnCheckGoodsSelected(sender, matches[0]);
            return;
        }
        StatusText.Text = matches.Count == 0 ? InventoryUiText.CheckNotFound : InventoryUiText.MultipleMatches;
        CheckSelector.Reset();
    }

    private void OnCheckAddClick(object sender, RoutedEventArgs e)
        => OnCheckSearchRequested(sender, CheckSelector.Text.Trim());

    private void OnRemoveCheckClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is CheckRow row)
        {
            _checkRows.Remove(row);
            Reindex(_checkRows);
            CheckTotalCountText.Text = _checkRows.Count.ToString();
            ApplyEditPermission();
        }
    }

    private async void OnSubmitCheckClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _checkRows.Count == 0)
        {
            return;
        }

        if (!Confirm(InventoryUiText.CheckConfirmTitle, InventoryUiText.CheckConfirm,
                InventoryUiText.CheckConfirmOk, InventoryUiText.CheckConfirmCancel, danger: true, owner: this))
        {
            return;
        }

        var lines = _checkRows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, 0m)).ToList();
        await RunAsync(() => _service.CheckAsync(new CreateCheckRequest(lines, CheckRemarkBox.Text)),
            InventoryUiText.CheckSuccess);
        _checkRows.Clear();
        CheckRemarkBox.Clear();
        CheckSelector.Reset();
        CheckTotalCountText.Text = "0";
        await QueryLogsAsync();
    }

    // ---------- 报损 ----------

    private async void OnOutboundGoodsSelected(object? sender, GoodsPickView goods)
    {
        if (goods.Stock <= 0m)
        {
            StatusText.Text = InventoryUiText.OutboundZeroStock;
        }
        else
        {
            var existing = _outboundRows.FirstOrDefault(x => x.GoodsId == goods.Id || x.Barcode == goods.Barcode);
            if (existing is not null)
            {
                if (existing.Qty < existing.CurrentStock)
                {
                    existing.Qty += 1;
                }
                else
                {
                    StatusText.Text = InventoryUiText.OutboundOverStock;
                }
            }
            else
            {
                _outboundRows.Add(new OutboundRow(goods));
            }
        }
        OutboundSelector.Reset();
        RefreshOutboundTotals();
        ApplyEditPermission();
        await Task.CompletedTask;
    }

    private async void OnOutboundSearchRequested(object? sender, string keyword)
    {
        var matches = await SearchGoodsAsync(keyword, CancellationToken.None);
        if (matches.Count == 1)
        {
            OnOutboundGoodsSelected(sender, matches[0]);
            return;
        }
        StatusText.Text = matches.Count == 0 ? InventoryUiText.CheckNotFound : InventoryUiText.MultipleMatches;
        OutboundSelector.Reset();
    }

    private void OnOutboundLocateClick(object sender, RoutedEventArgs e)
        => OnOutboundSearchRequested(sender, OutboundSelector.Text.Trim());

    private void OnRemoveOutboundClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is OutboundRow row)
        {
            _outboundRows.Remove(row);
            RefreshOutboundTotals();
            ApplyEditPermission();
        }
    }

    private void RefreshOutboundTotals()
    {
        Reindex(_outboundRows);
        OutboundTotalQtyText.Text = _outboundRows.Sum(x => x.Qty).ToString();
        OutboundTotalAmountText.Text = $"- ￥{_outboundRows.Sum(x => x.SubTotal):N2}";
    }

    private async void OnSubmitOutboundClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _outboundRows.Count == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(OutboundReasonBox.Text))
        {
            StatusText.Text = InventoryUiText.OutboundReasonRequired;
            return;
        }

        if (_outboundRows.Any(x => x.Qty > x.CurrentStock))
        {
            StatusText.Text = InventoryUiText.OutboundOverStock;
            return;
        }

        if (!Confirm(InventoryUiText.OutboundConfirmTitle, InventoryUiText.OutboundConfirm,
                InventoryUiText.OutboundConfirmOk, InventoryUiText.OutboundConfirmCancel, danger: true, owner: this))
        {
            return;
        }

        var lines = _outboundRows.Select(x => new InventoryLineInput(x.GoodsId, x.Qty, x.Price)).ToList();
        await RunAsync(() => _service.OutboundAsync(new CreateOutboundRequest(lines, OutboundReasonBox.Text)),
            InventoryUiText.OutboundSuccess);
        _outboundRows.Clear();
        OutboundReasonBox.Clear();
        OutboundSelector.Reset();
        RefreshOutboundTotals();
        await QueryLogsAsync();
    }

    // ---------- 库存流水 ----------

    private void OnLogGoodsSelected(object? sender, GoodsPickView goods)
    {
        _logBarcode = goods.Barcode;
        _ = QueryLogsAsync();
    }

    private async void OnLogSearchRequested(object? sender, string keyword)
    {
        var matches = await SearchGoodsAsync(keyword, CancellationToken.None);
        _logBarcode = matches.Count == 1 ? matches[0].Barcode : null;
        await QueryLogsAsync();
        if (matches.Count == 0)
        {
            StatusText.Text = InventoryUiText.BarcodeNotFound;
        }
    }

    private void OnLogFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = QueryLogsAsync();
        }
    }

    private async Task QueryLogsAsync()
    {
        var selectedType = LogTypeCombo.SelectedItem as string;
        var type = selectedType is null
            ? null
            : selectedType[(selectedType.LastIndexOf('(') + 1)..].TrimEnd(')');
        var logs = await _service.QueryStockLogsAsync(new StockLogQuery(
            Barcode: _logBarcode,
            OrderNo: string.IsNullOrWhiteSpace(LogOrderNoBox.Text) ? null : LogOrderNoBox.Text.Trim(),
            Type: type));
        StockLogsGrid.ItemsSource = logs.Select(x => new StockLogRowView(x)).ToList();
    }

    private async void OnQueryLogsClick(object sender, RoutedEventArgs e) => await QueryLogsAsync();

    private async void OnShowLogDetailClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not StockLogRowView row || row.Source.OrderNo is null)
        {
            return;
        }

        var logs = await _service.QueryStockLogsAsync(new StockLogQuery(OrderNo: row.Source.OrderNo));
        new StockLogDetailWindow(row.Source.OrderNo, row.Source.Type, logs) { Owner = this }.ShowDialog();
    }

    // ---------- 进销存财报 ----------

    private void OnAnalysisGoodsSelected(object? sender, GoodsPickView goods)
    {
        _analysisKeyword = goods.Barcode;
        AnalysisKeywordSelector.Text = goods.Barcode;
    }

    private void OnAnalysisSearchRequested(object? sender, string keyword) => _analysisKeyword = keyword;

    private void OnAnalysisQuick7Click(object sender, RoutedEventArgs e)
    {
        AnalysisStartPicker.SelectedDate = DateTime.Today.AddDays(-6);
        AnalysisEndPicker.SelectedDate = DateTime.Today;
        _ = QueryAnalysisAsync();
    }

    private void OnAnalysisQuickMonthClick(object sender, RoutedEventArgs e)
    {
        AnalysisStartPicker.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        AnalysisEndPicker.SelectedDate = DateTime.Today;
        _ = QueryAnalysisAsync();
    }

    private void OnAnalysisQuickLastMonthClick(object sender, RoutedEventArgs e)
    {
        var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        AnalysisStartPicker.SelectedDate = first;
        AnalysisEndPicker.SelectedDate = first.AddMonths(1).AddDays(-1);
        _ = QueryAnalysisAsync();
    }

    private async Task QueryAnalysisAsync()
    {
        var report = await _service.GetStockAnalysisReportAsync(new StockAnalysisQuery(
            AnalysisStartPicker.SelectedDate, AnalysisEndPicker.SelectedDate, _analysisKeyword));
        AnalysisGrid.ItemsSource = report.Rows.Select(x => new StockAnalysisRowView(x)).ToList();
        AnalysisTotalText.Text =
            $"入库 {report.TotalInbound} · 退回 {report.TotalReturn} · 销售 {report.TotalSale} · 报损 {report.TotalScrap} · " +
            $"盘点 {report.TotalCheck} · 净变动 {report.TotalNetChange} · 资产流失 -￥{report.TotalLossAmount:N2}";
    }

    private async void OnAnalysisQueryClick(object sender, RoutedEventArgs e) => await QueryAnalysisAsync();

    private void OnAnalysisExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = "门店进销存盈亏财报.xlsx",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var items = AnalysisGrid.ItemsSource?.Cast<StockAnalysisRowView>().ToList() ?? [];
        try
        {
            XlsxExport.Write(dialog.FileName, "进销存明细",
                ["审计标的物 (商品)", "国际条码", "采购入库", "售后退回", "销售卖出", "报损销毁", "盘点盈亏", "期间净变动", "进货成本价", "资产流失总额"],
                items.Select(x => (IReadOnlyList<string>)
                [
                    x.Source.GoodsName, x.Source.GoodsBarcode, x.InboundText, x.ReturnText, x.SaleText,
                    x.ScrapText, x.CheckText, x.NetText, x.PurchasePriceText, x.LossText
                ]).ToList());
            StatusText.Text = $"Excel 报表已导出：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"导出失败（文件可能正被 Excel 占用）：{ex.Message}";
        }
    }

    // ---------- 周转预警 ----------

    private async Task LoadTurnoverAsync()
    {
        var warnings = await _service.GetTurnoverWarningsAsync();
        _trend = await _service.GetWarningTrendAsync();
        ReplenishGrid.ItemsSource = warnings.Replenish.Select((x, i) => new TurnoverRowView(x, i + 1)).ToList();
        DeadStockGrid.ItemsSource = warnings.DeadStock.Select((x, i) => new TurnoverRowView(x, i + 1)).ToList();
        RefreshBlackList();
        DrawTrendChart();
    }

    private void OnBlackListTypeChanged(object? sender, RoutedEventArgs e) => RefreshBlackList();

    private void RefreshBlackList()
    {
        if (_trend is null)
        {
            return;
        }

        var items = BlackReplenishRadio.IsChecked == true ? _trend.TopReplenishFreq : _trend.TopDeadStockFreq;
        BlackListBox.ItemsSource = items.Select((name, index) => $"{index + 1}. {name}").ToList();
    }

    private void DrawTrendChart()
    {
        TrendCanvas.Children.Clear();
        if (_trend is null || TrendCanvas.ActualWidth <= 0 || TrendCanvas.ActualHeight <= 0)
        {
            return;
        }

        var width = TrendCanvas.ActualWidth - 50;
        var height = TrendCanvas.ActualHeight - 40;
        var max = Math.Max(1, _trend.ReplenishCounts.Concat(_trend.DeadStockCounts).Max());
        var stepX = width / 29d;

        AddPolyline(_trend.ReplenishCounts, InventoryPalette.Primary, false, width, height, max, stepX);
        AddPolyline(_trend.DeadStockCounts, InventoryPalette.Muted, true, width, height, max, stepX);

        for (var i = 0; i < _trend.Dates.Count; i += 5)
        {
            var label = new TextBlock { Text = _trend.Dates[i], FontSize = 10, Foreground = InventoryPalette.Muted };
            Canvas.SetLeft(label, i * stepX);
            Canvas.SetTop(label, height + 8);
            TrendCanvas.Children.Add(label);
        }
    }

    private void AddPolyline(
        IReadOnlyList<int> values, Brush brush, bool dashed,
        double width, double height, int max, double stepX)
    {
        var points = values.Select((value, index) =>
            new Point(index * stepX, height - value / (double)max * height)).ToList();
        var polyline = new Polyline
        {
            Points = new PointCollection(points),
            Stroke = brush,
            StrokeThickness = 2,
            StrokeDashArray = dashed ? new DoubleCollection([4, 3]) : new DoubleCollection()
        };
        Canvas.SetLeft(polyline, 24);
        Canvas.SetTop(polyline, 12);
        TrendCanvas.Children.Add(polyline);
    }

    private async void OnTrendTimerTick(object? sender, EventArgs e)
    {
        try
        {
            await LoadTurnoverAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"周转预警刷新失败：{ex.Message}";
        }
    }

    private void OnExportReplenishClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "智能采购建议单.xlsx", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var rows = ReplenishGrid.ItemsSource?.Cast<TurnoverRowView>().ToList() ?? [];
        try
        {
            XlsxExport.Write(dialog.FileName, "采购明细",
                ["序号", "商品名称", "当前库存", "建议补货量", "实际采购量", "备注"],
                rows.Select((x, i) => (IReadOnlyList<string>)
                [
                    (i + 1).ToString(), x.Source.GoodsName, x.Source.CurrentStock.ToString("0.###"),
                    x.Source.SuggestedQty.ToString("0.###"), string.Empty, string.Empty
                ]).ToList());
            StatusText.Text = $"采购建议单已导出：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"导出失败（文件可能正被 Excel 占用）：{ex.Message}";
        }
    }

    private void OnExportDeadClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "积压库存清仓单.xlsx", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var rows = DeadStockGrid.ItemsSource?.Cast<TurnoverRowView>().ToList() ?? [];
        try
        {
            XlsxExport.Write(dialog.FileName, "清仓明细",
                ["序号", "僵尸商品名称", "积压库存", "滞销天数", "处理方案"],
                rows.Select((x, i) => (IReadOnlyList<string>)
                [
                    (i + 1).ToString(), x.Source.GoodsName, x.Source.CurrentStock.ToString("0.###"),
                    x.Source.DeadDays.ToString(), string.Empty
                ]).ToList());
            StatusText.Text = $"清仓单已导出：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"导出失败（文件可能正被 Excel 占用）：{ex.Message}";
        }
    }

    // ---------- 手工改库存（D-024） ----------

    private void OnManualGoodsSelected(object? sender, GoodsPickView goods)
    {
        _manualGoods = goods;
        ManualCurrentStockText.Text = goods.Stock.ToString("0.###");
        ManualTargetStockBox.Text = goods.Stock.ToString("0.###");
    }

    private async void OnManualAdjustClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            return;
        }
        if (_manualGoods is null)
        {
            StatusText.Text = "请先选择商品。";
            return;
        }
        if (!decimal.TryParse(ManualTargetStockBox.Text, out var target) || target < 0m)
        {
            StatusText.Text = "目标库存必须是不小于 0 的数字。";
            return;
        }

        if (!Confirm(InventoryUiText.ManualAdjustConfirmTitle, InventoryUiText.ManualAdjustConfirm,
                InventoryUiText.ManualAdjustConfirmOk, InventoryUiText.ManualAdjustConfirmCancel, owner: this))
        {
            return;
        }

        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            await RunAsync(() => _service.ManualAdjustAsync(new ManualAdjustRequest(
                _manualGoods.Id, target, ManualReasonBox.Text)), InventoryUiText.ManualAdjustSuccess);
            ManualReasonBox.Clear();
            await QueryLogsAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"手工改库存失败：{ex.Message}";
        }
        finally
        {
            if (sender is Button btn2) btn2.IsEnabled = CanEdit;
        }
    }
}
