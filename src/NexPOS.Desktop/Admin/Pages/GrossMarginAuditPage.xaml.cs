using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

public partial class GrossMarginAuditPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly OrderQueryService _orderQuery;
    private readonly OrderRefundService _orderRefund;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly CurrentUserSession _session;

    private int _currentPage = 1;
    private int _pageSize = 50;

    public GrossMarginAuditPage(
        FinanceAnalyticsService finance,
        OrderQueryService orderQuery,
        OrderRefundService orderRefund,
        ReceiptPrintCoordinator receiptPrint,
        CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _orderQuery = orderQuery;
        _orderRefund = orderRefund;
        _receiptPrint = receiptPrint;
        _session = session;

        KeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = LoadAsync(); };
        KeywordBox.Cleared += () => { _currentPage = 1; _ = LoadAsync(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            AuditGrid,
            item => { if (item is AuditGridRow r) OpenOrder(r.OrderNo); },
            item => item is AuditGridRow r
                ? DataGridRowInteractions.CreateMenu(DataGridRowInteractions.CreateItem("查看订单详情", () => OpenOrder(r.OrderNo)))
                : null);

        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyGrossMarginAudit;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在执行毛利快照审计...");
        try
        {
            GrossMarginAuditPageDto page;
            using (_session.BeginAdminScope())
            {
                page = await _finance.GetGrossMarginAuditAsync(KeywordBox.Text.Trim(), AnomalyOnlyCheck.IsChecked == true, _currentPage, _pageSize);
            }

            AuditSummaryText.Text = page.AnomalyCount > 0 ? $"发现 {page.AnomalyCount} 条异常毛利/缺失成本记录" : "全部记录成本快照正常";
            AuditGrid.ItemsSource = page.Items.Select(x => new AuditGridRow(x)).ToList();
            Pager.Update(_currentPage, _pageSize, page.Total);

            if (page.Items.Count == 0)
                GridStateOverlay.ShowEmpty("暂无毛利审计记录", "当前筛选条件下无订单商品明细。");
            else
                GridStateOverlay.Hide();
        }
        catch (Exception ex)
        {
            GridStateOverlay.ShowError("审计加载失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e) { if (IsLoaded) { _currentPage = 1; _ = LoadAsync(); } }
    private void OnSearchClick(object sender, RoutedEventArgs e) { _currentPage = 1; _ = LoadAsync(); }
    private void OnPageChanged(int page, int pageSize) { _currentPage = page; _pageSize = pageSize; _ = LoadAsync(); }

    private void OnOrderNoClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AuditGridRow r }) OpenOrder(r.OrderNo);
    }

    private async void OpenOrder(string orderNo)
    {
        try
        {
            OrderDetailView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _orderQuery.GetDetailAsync(orderNo);
            }

            if (detail is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, $"未找到订单：{orderNo}");
                return;
            }

            new OrderDetailWindow(detail)
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"打开订单详情失败：{ex.Message}");
        }
    }

    private sealed class AuditGridRow
    {
        public AuditGridRow(GrossMarginAuditItemDto source) => Source = source;
        public GrossMarginAuditItemDto Source { get; }
        public string CreateTimeText => Source.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string OrderNo => Source.OrderNo;
        public string GoodsName => Source.GoodsName;
        public decimal SalePrice => Source.SalePrice;
        public decimal ActualPrice => Source.ActualPrice;
        public decimal PurchasePrice => Source.PurchasePrice;
        public decimal UnitProfit => Source.UnitProfit;
        public string MarginText => Source.IsMissingCost ? "缺失成本" : $"{Source.ProfitMarginPercent:0.00}%";
        public string StatusText => Source.IsMissingCost ? "缺失成本" : (Source.IsNegativeProfit ? "负毛利异常" : "正常");
    }
}
