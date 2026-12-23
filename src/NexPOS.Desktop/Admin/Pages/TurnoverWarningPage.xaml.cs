using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Inventory;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.4 周转预警中心工作区页（智能补货预警 / 滞销积压预警 + 历史快照趋势摘要）。
/// </summary>
public partial class TurnoverWarningPage : UserControl, IAdminPage
{
    private readonly InventoryManagementService _inventoryService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private TurnoverWarningView _warnings = new([], [], [], []);

    public TurnoverWarningPage(
        InventoryManagementService inventoryService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _inventoryService = inventoryService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += BindFiltered;
        KeywordBox.Cleared += BindFiltered;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyTurnoverWarning;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new TurnoverWarningPageState(KeywordBox.Text.Trim()));
    }

    public void DisposePage()
    {
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<TurnoverWarningPageState>(PageKey);
        if (saved is null) return;
        KeywordBox.Text = saved.Keyword;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在计算商品周转与补货预警...");
        try
        {
            WarningTrendView trend;
            using (_session.BeginAdminScope())
            {
                _warnings = await _inventoryService.GetTurnoverWarningsAsync();
                trend = await _inventoryService.GetWarningTrendAsync();
            }

            TrendSummaryText.Text = trend.Dates.Count == 0
                ? "近期暂无历史预警快照记录（后台定时巡检或次日自动生成）。"
                : $"近 {trend.Dates.Count} 次巡检快照：最新补货预警 {trend.ReplenishCounts.LastOrDefault()} 项，滞销积压 {trend.DeadStockCounts.LastOrDefault()} 项。";

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            ReplenishGrid.ItemsSource = Array.Empty<TurnoverRowView>();
            DeadStockGrid.ItemsSource = Array.Empty<TurnoverRowView>();
            GridStateOverlay.ShowError("无法加载周转预警", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            ReplenishGrid.ItemsSource = Array.Empty<TurnoverRowView>();
            DeadStockGrid.ItemsSource = Array.Empty<TurnoverRowView>();
            GridStateOverlay.ShowError("加载周转预警失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var replenish = _warnings.Replenish
            .Where(x => string.IsNullOrWhiteSpace(kw) || x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Select((x, i) => new TurnoverRowView(x, i + 1))
            .ToList();
        var deadStock = _warnings.DeadStock
            .Where(x => string.IsNullOrWhiteSpace(kw) || x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Select((x, i) => new TurnoverRowView(x, i + 1))
            .ToList();

        ReplenishGrid.ItemsSource = replenish;
        DeadStockGrid.ItemsSource = deadStock;
        ReplenishCountBadge.Text = $"{replenish.Count} 项";
        DeadStockCountBadge.Text = $"{deadStock.Count} 项";
        SummaryBadgeText.Text = $"补货预警 {replenish.Count} 项 · 滞销积压 {deadStock.Count} 项";
        SaveState(_stateStore);

        if (replenish.Count == 0 && deadStock.Count == 0)
        {
            GridStateOverlay.ShowEmpty("库存周转健康", "当前无需要紧急补货或严重滞销的商品。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => BindFiltered();

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
}
