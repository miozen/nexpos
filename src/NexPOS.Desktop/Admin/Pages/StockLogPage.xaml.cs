using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Inventory;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.4 库存流水工作区页（复用 InventoryManagementService.QueryStockLogsAsync 与 StockLogDetailWindow 单据审计）。
/// </summary>
public partial class StockLogPage : UserControl, IAdminPage
{
    private readonly InventoryManagementService _inventoryService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;
    private readonly OrderQueryService? _orderQueryService;
    private readonly ReceiptPrintCoordinator? _receiptPrint;

    private List<StockLogView> _allLogs = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public StockLogPage(
        InventoryManagementService inventoryService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore,
        OrderQueryService? orderQueryService = null,
        ReceiptPrintCoordinator? receiptPrint = null)
    {
        InitializeComponent();
        _inventoryService = inventoryService;
        _session = session;
        _stateStore = stateStore;
        _orderQueryService = orderQueryService;
        _receiptPrint = receiptPrint;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFiltered(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFiltered(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            LogsGrid,
            item =>
            {
                if (item is StockLogRowView row)
                {
                    OpenAuditDetail(row.Source);
                }
            },
            item =>
            {
                if (item is not StockLogRowView row) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("查看单据审计", () => OpenAuditDetail(row.Source)));
            });

        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyStockLog;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new StockLogPageState(
            KeywordBox.Text.Trim(),
            TypeCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<StockLogPageState>(PageKey);
        if (saved is null) return;
        _suppressFilters = true;
        KeywordBox.Text = saved.Keyword;
        TypeCombo.SelectedIndex = Math.Clamp(saved.TypeIndex, 0, 6);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _suppressFilters = false;
    }

    private string? SelectedTypeTag =>
        (TypeCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && !string.IsNullOrWhiteSpace(tag) ? tag : null;

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载库存流水...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _allLogs = await _inventoryService.QueryStockLogsAsync(new StockLogQuery(Type: SelectedTypeTag));
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            LogsGrid.ItemsSource = Array.Empty<StockLogRowView>();
            GridStateOverlay.ShowError("无法加载库存流水", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            LogsGrid.ItemsSource = Array.Empty<StockLogRowView>();
            GridStateOverlay.ShowError("加载库存流水失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var filtered = _allLogs
            .Where(x => string.IsNullOrWhiteSpace(kw)
                || x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(x.GoodsBarcode) && x.GoodsBarcode.Contains(kw, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(x.OrderNo) && x.OrderNo.Contains(kw, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(x.Remark) && x.Remark.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new StockLogRowView(x))
            .ToList();

        LogsGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无库存流水", "发生入库、销售、退货、盘点、报损或手工调整后将自动记录流水。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _currentPage = 1;
        _ = LoadAsync();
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
        BindFiltered();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is StockLogRowView row)
        {
            OpenAuditDetail(row.Source);
        }
    }

    private async void OpenAuditDetail(StockLogView log)
    {
        var orderNo = (log.OrderNo ?? string.Empty).Trim();
        var isSalesOrder = _orderQueryService is not null &&
                           (orderNo.StartsWith("REQ", StringComparison.OrdinalIgnoreCase) ||
                            orderNo.StartsWith("QDP", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(log.Type, "SALE", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(log.Type, "RETURN", StringComparison.OrdinalIgnoreCase));
        if (isSalesOrder && !string.IsNullOrWhiteSpace(orderNo))
        {
            try
            {
                OrderDetailView? detail;
                using (_session.BeginAdminScope())
                {
                    detail = await _orderQueryService!.GetDetailAsync(orderNo);
                }

                if (detail is not null)
                {
                    new OrderDetailWindow(detail, _receiptPrint is null ? null : async no =>
                    {
                        using (_session.BeginAdminScope())
                        {
                            return await _receiptPrint.ReprintAsync(no);
                        }
                    })
                    {
                        Owner = Window.GetWindow(this)
                    }.ShowDialog();
                    return;
                }
            }
            catch
            {
                // 若非正式销售单或查无记录，平滑回退仓储单据审计弹窗
            }
        }

        var related = string.IsNullOrWhiteSpace(orderNo)
            ? new List<StockLogView> { log }
            : _allLogs.Where(x => string.Equals(x.OrderNo, orderNo, StringComparison.Ordinal)).ToList();
        new StockLogDetailWindow(orderNo, log.Type, related)
        {
            Owner = Window.GetWindow(this)
        }.ShowDialog();
    }
}
