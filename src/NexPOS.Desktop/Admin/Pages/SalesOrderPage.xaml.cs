using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.5 销售单据与退款管理工作区页（复用 OrderQueryService / OrderRefundService / ReceiptPrintCoordinator，严格在独立管理员作用域内执行）。
/// </summary>
public partial class SalesOrderPage : UserControl, IAdminPage
{
    private readonly OrderQueryService _orderQueryService;
    private readonly OrderRefundService _orderRefundService;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<OrderHeaderView> _allOrders = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public SalesOrderPage(
        OrderQueryService orderQueryService,
        OrderRefundService orderRefundService,
        ReceiptPrintCoordinator receiptPrint,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _orderQueryService = orderQueryService;
        _orderRefundService = orderRefundService;
        _receiptPrint = receiptPrint;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFiltered(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFiltered(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadOrdersAsync();

        DataGridRowInteractions.Attach(
            OrdersGrid,
            item =>
            {
                if (item is SalesOrderGridRow row)
                {
                    _ = OpenDetailAsync(row.OrderNo);
                }
            },
            item =>
            {
                if (item is not SalesOrderGridRow row) return null;
                var menuItems = new List<object>
                {
                    DataGridRowInteractions.CreateItem("查看订单详情", () => _ = OpenDetailAsync(row.OrderNo)),
                    DataGridRowInteractions.CreateItem("重打小票（不开钱箱）", () => _ = ReprintAsync(row.OrderNo))
                };
                if (CanRefund)
                {
                    menuItems.Add(DataGridRowInteractions.CreateSeparator());
                    menuItems.Add(DataGridRowInteractions.CreateItem("整单退款", () => _ = FullRefundAsync(row), isDanger: true, isEnabled: row.CanRefund));
                    menuItems.Add(DataGridRowInteractions.CreateItem("部分退款", () => _ = PartialRefundAsync(row), isEnabled: row.CanRefund));
                }

                return DataGridRowInteractions.CreateMenu(menuItems.ToArray());
            });

        Loaded += async (_, _) => await LoadOrdersAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySalesOrders;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new SalesOrderPageState(
            KeywordBox.Text.Trim(),
            StatusCombo.SelectedIndex,
            StartDatePicker.SelectedDate,
            EndDatePicker.SelectedDate,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<SalesOrderPageState>(PageKey);
        if (saved is null) return;
        _suppressFilters = true;
        KeywordBox.Text = saved.Keyword;
        StatusCombo.SelectedIndex = Math.Clamp(saved.StatusIndex, 0, 3);
        StartDatePicker.SelectedDate = saved.StartDate;
        EndDatePicker.SelectedDate = saved.EndDate;
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _suppressFilters = false;
    }

    private bool CanRefund => _session.HasAdminPermission(PermissionCatalog.OrderReturn);

    private string? SelectedStatusTag =>
        (StatusCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && !string.IsNullOrWhiteSpace(tag) ? tag : null;

    private async Task LoadOrdersAsync()
    {
        GridStateOverlay.ShowLoading("正在加载销售单据...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _allOrders = await _orderQueryService.ListOrdersAsync();
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            OrdersGrid.ItemsSource = Array.Empty<SalesOrderGridRow>();
            GridStateOverlay.ShowError("无法加载销售单据", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            OrdersGrid.ItemsSource = Array.Empty<SalesOrderGridRow>();
            GridStateOverlay.ShowError("加载销售单据失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var statusFilter = SelectedStatusTag;
        var startDate = StartDatePicker.SelectedDate?.Date;
        var endDate = EndDatePicker.SelectedDate?.Date.AddDays(1).AddTicks(-1);

        IEnumerable<OrderHeaderView> query = _allOrders;
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.OrderNo.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.MemberName) && x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(x.RefundReason) && x.RefundReason.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            query = query.Where(x => string.Equals(x.Status, statusFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (startDate.HasValue)
        {
            query = query.Where(x => x.PaymentTime.ToLocalTime() >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            query = query.Where(x => x.PaymentTime.ToLocalTime() <= endDate.Value);
        }

        var filtered = query.ToList();
        var paySum = filtered.Sum(x => x.PayAmount);
        var costSum = filtered.Sum(x => x.CostAmount);
        var profitSum = paySum - costSum;
        var refundedCount = filtered.Count(x => x.Status.Contains("REFUND", StringComparison.OrdinalIgnoreCase) || x.Status.Contains("RETURN", StringComparison.OrdinalIgnoreCase));
        KpiPayTotal.Text = $"¥{paySum:N2}";
        KpiCostTotal.Text = $"¥{costSum:N2}";
        KpiProfitTotal.Text = $"¥{profitSum:N2}";
        KpiOrderCount.Text = refundedCount > 0 ? $"{filtered.Count} 单（退 {refundedCount}）" : $"{filtered.Count} 单";

        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new SalesOrderGridRow(x, CanRefund))
            .ToList();

        OrdersGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无销售单据", "在前台收银台完成结算后，订单将实时出现在此处。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _currentPage = 1;
        BindFiltered();
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindFiltered();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        HighlightQuickButton(null);
        BindFiltered();
    }

    private void OnQuickDateClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var today = DateTime.Today;
        switch (tag)
        {
            case "today":
                StartDatePicker.SelectedDate = today;
                EndDatePicker.SelectedDate = today;
                break;
            case "7d":
                StartDatePicker.SelectedDate = today.AddDays(-6);
                EndDatePicker.SelectedDate = today;
                break;
            case "30d":
                StartDatePicker.SelectedDate = today.AddDays(-29);
                EndDatePicker.SelectedDate = today;
                break;
            case "month":
                StartDatePicker.SelectedDate = new DateTime(today.Year, today.Month, 1);
                EndDatePicker.SelectedDate = today;
                break;
            default:
                StartDatePicker.SelectedDate = null;
                EndDatePicker.SelectedDate = null;
                break;
        }

        HighlightQuickButton(btn);
        _currentPage = 1;
        BindFiltered();
    }

    private void HighlightQuickButton(Button? active)
    {
        var softStyle = TryFindResource("SoftPrimaryButton") as Style;
        var outlineStyle = TryFindResource("OutlineButton") as Style;
        foreach (var btn in new[] { QuickTodayButton, Quick7DaysButton, Quick30DaysButton, QuickMonthButton, QuickAllButton })
        {
            btn.Style = ReferenceEquals(btn, active) ? softStyle : outlineStyle;
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadOrdersAsync();

    private void OnDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is SalesOrderGridRow row)
        {
            _ = OpenDetailAsync(row.OrderNo);
        }
    }

    private void OnFullRefundRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is SalesOrderGridRow row)
        {
            _ = FullRefundAsync(row);
        }
    }

    private void OnPartialRefundRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is SalesOrderGridRow row)
        {
            _ = PartialRefundAsync(row);
        }
    }

    private void OnReprintRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is SalesOrderGridRow row)
        {
            _ = ReprintAsync(row.OrderNo);
        }
    }

    private async Task OpenDetailAsync(string orderNo)
    {
        try
        {
            OrderDetailView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _orderQueryService.GetDetailAsync(orderNo);
            }

            if (detail is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "订单不存在或已被删除。", autoHide: true);
                return;
            }

            new OrderDetailWindow(detail, async no =>
            {
                using (_session.BeginAdminScope())
                {
                    return await _receiptPrint.ReprintAsync(no);
                }
            })
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取订单详情失败：{ex.Message}");
        }
    }

    private bool _isRefunding;

    private async Task FullRefundAsync(SalesOrderGridRow row)
    {
        if (_isRefunding) return;
        if (!CanRefund || !row.CanRefund)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前订单状态或账号权限不支持退款。", autoHide: true);
            return;
        }

        if (!PartialRefundDialog.ConfirmFullRefund(
                Window.GetWindow(this), row.OrderNo, row.FinalSalesAmount, out var reason))
        {
            return;
        }

        await ExecuteRefundAsync(new RefundRequest(row.OrderNo, $"RET{DateTime.UtcNow.Ticks}", true, null, reason));
    }

    private async Task PartialRefundAsync(SalesOrderGridRow row)
    {
        if (_isRefunding) return;
        if (!CanRefund || !row.CanRefund)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前订单状态或账号权限不支持退款。", autoHide: true);
            return;
        }

        try
        {
            OrderDetailView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _orderQueryService.GetDetailAsync(row.OrderNo);
            }

            if (detail is null) return;
            var returnable = detail.Lines.Where(x => x.ReturnQuantity < x.Quantity).ToList();
            if (returnable.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "该订单已无可退商品。", autoHide: true);
                return;
            }

            var dialog = new PartialRefundDialog(returnable, maxRefundableAmount: detail.Header.FinalSalesAmount) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is null) return;

            await ExecuteRefundAsync(new RefundRequest(row.OrderNo, $"PRET{DateTime.UtcNow.Ticks}", false, dialog.Result, dialog.RefundReason));
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"部分退款失败：{ex.Message}");
        }
    }

    private async Task ExecuteRefundAsync(RefundRequest request)
    {
        if (_isRefunding) return;
        _isRefunding = true;
        try
        {
            RefundResult result;
            using (_session.BeginAdminScope())
            {
                result = await _orderRefundService.RefundAsync(request);
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"退款成功：订单 {result.OrderNo}，退款金额 ¥{result.RefundAmount:N2}。", autoHide: true);
            await LoadOrdersAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"退款失败：{ex.Message}");
        }
        finally
        {
            _isRefunding = false;
        }
    }

    private async Task ReprintAsync(string orderNo)
    {
        try
        {
            bool sent;
            using (_session.BeginAdminScope())
            {
                sent = await _receiptPrint.ReprintAsync(orderNo);
            }

            FeedbackBar.Show(
                sent ? FeedbackLevel.Success : FeedbackLevel.Warning,
                sent ? $"订单 {orderNo} 小票已发送至默认打印机（未开钱箱）。" : "未发送小票（未配置打印机或打印失败）。",
                autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"重打小票失败：{ex.Message}");
        }
    }

    private sealed class SalesOrderGridRow
    {
        public SalesOrderGridRow(OrderHeaderView order, bool canRefundPermission)
        {
            OrderNo = order.OrderNo;
            MemberName = string.IsNullOrWhiteSpace(order.MemberName) ? "散客" : order.MemberName;
            PayAmount = order.PayAmount;
            FinalSalesAmount = order.FinalSalesAmount;
            CostAmount = order.CostAmount;
            ProfitAmount = order.PayAmount - order.CostAmount;
            PaymentTimeText = order.PaymentTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            RefundReason = order.RefundReason ?? string.Empty;

            var (label, bg, fg) = OrderDetailWindow.FormatOrderStatus(order.Status);
            StatusLabel = label;
            StatusBackground = bg;
            StatusForeground = fg;

            var code = (order.Status ?? string.Empty).Trim().ToUpperInvariant();
            CanRefund = canRefundPermission && code is "PAID" or "PARTIAL_REFUNDED" or "SUCCESS" or "PARTIAL_RETURN";
        }

        public string OrderNo { get; }
        public string MemberName { get; }
        public string StatusLabel { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
        public decimal PayAmount { get; }
        public decimal FinalSalesAmount { get; }
        public decimal CostAmount { get; }
        public decimal ProfitAmount { get; }
        public string PaymentTimeText { get; }
        public string RefundReason { get; }
        public bool CanRefund { get; }
    }
}
