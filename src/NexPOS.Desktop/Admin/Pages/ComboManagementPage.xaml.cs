using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.2 组合套餐管理工作区页（遵循 D-031 全局统一模糊搜索契约，复用 GoodsManagementService 与 ComboEditorWindow）。
/// </summary>
public partial class ComboManagementPage : UserControl, IAdminPage
{
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private GoodsCatalogView _catalog = new([], [], []);
    private int _currentPage = 1;
    private int _pageSize = 50;

    public ComboManagementPage(
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindCombos(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindCombos(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            CombosGrid,
            item =>
            {
                if (CanEdit && item is ComboGridRow row)
                {
                    _ = EditComboAsync(row.Product);
                }
            },
            item =>
            {
                if (!CanEdit || item is not ComboGridRow row) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("编辑", () => _ = EditComboAsync(row.Product)),
                    DataGridRowInteractions.CreateItem("配置子品", () => OpenComboEditor(row.Product)),
                    DataGridRowInteractions.CreateSeparator(),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteComboAsync(row.Product), isDanger: true));
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyGoodsCombo;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new ComboManagementPageState(
            KeywordBox.Text.Trim(),
            StatusCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<ComboManagementPageState>(PageKey);
        if (saved is null) return;
        KeywordBox.Text = saved.Keyword;
        StatusCombo.SelectedIndex = Math.Clamp(saved.StatusFilterIndex, 0, 2);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.GoodsView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.GoodsEdit);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
        AddComboButton.IsEnabled = CanEdit;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载组合套餐...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _catalog = await _goodsService.GetCatalogAsync();
            }

            BindCombos();
        }
        catch (BusinessException ex)
        {
            CombosGrid.ItemsSource = Array.Empty<ComboGridRow>();
            GridStateOverlay.ShowError("无法加载套餐管理", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            CombosGrid.ItemsSource = Array.Empty<ComboGridRow>();
            GridStateOverlay.ShowError("加载套餐管理失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindCombos()
    {
        var kw = KeywordBox.Text.Trim();
        var statusIndex = StatusCombo.SelectedIndex;

        IEnumerable<ProductView> query = _catalog.Products.Where(x => x.IsCombo);
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.Barcode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.BrandName) && x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        if (statusIndex == 1) query = query.Where(x => string.Equals(x.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase));
        else if (statusIndex == 2) query = query.Where(x => !string.Equals(x.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase));

        var filtered = query.ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new ComboGridRow(x))
            .ToList();

        CombosGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无组合套餐", "点击“新增”创建并勾选“组合套餐”，再通过“配置子品”维护明细。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindCombos();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        BindCombos();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        KeywordBox.Text = string.Empty;
        StatusCombo.SelectedIndex = 0;
        _currentPage = 1;
        BindCombos();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private async void OnAddComboClick(object sender, RoutedEventArgs e)
    {
        var editor = new ProductEditorWindow(_catalog.Brands, _catalog.Categories, null, LoadPriceMatrixScopedAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(() => _goodsService.AddProductAsync(editor.Request), "套餐商品已新增。");
    }

    private async void OnEditComboClick(object sender, RoutedEventArgs e)
    {
        if (CombosGrid.SelectedItem is not ComboGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要修改的套餐。", autoHide: true);
            return;
        }

        await EditComboAsync(row.Product);
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ComboGridRow row)
        {
            await EditComboAsync(row.Product);
        }
    }

    private async Task EditComboAsync(ProductView product)
    {
        var editor = new ProductEditorWindow(_catalog.Brands, _catalog.Categories, product, LoadPriceMatrixScopedAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(() => _goodsService.UpdateProductAsync(product.Id, editor.UpdateRequest), $"套餐「{product.Name}」已更新。");
    }

    private void OnConfigItemsClick(object sender, RoutedEventArgs e)
    {
        if (CombosGrid.SelectedItem is not ComboGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要配置子品的套餐。", autoHide: true);
            return;
        }

        OpenComboEditor(row.Product);
    }

    private void OnConfigRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ComboGridRow row)
        {
            OpenComboEditor(row.Product);
        }
    }

    private void OpenComboEditor(ProductView product)
    {
        using (_session.BeginAdminScope())
        {
            new ComboEditorWindow(_goodsService, product)
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }

        FeedbackBar.Show(FeedbackLevel.Success, $"套餐「{product.Name}」子品配置已更新。", autoHide: true);
    }

    private async void OnDeleteComboClick(object sender, RoutedEventArgs e)
    {
        if (CombosGrid.SelectedItem is not ComboGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要删除的套餐。", autoHide: true);
            return;
        }

        await DeleteComboAsync(row.Product);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ComboGridRow row)
        {
            await DeleteComboAsync(row.Product);
        }
    }

    private async Task DeleteComboAsync(ProductView product)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认",
                $"确认删除套餐「{product.Name}」吗？此操作不可撤销。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await ExecuteScopedAsync(() => _goodsService.RemoveProductAsync(product.Id), $"套餐「{product.Name}」已删除。");
    }

    private async Task<PriceMatrixContext> LoadPriceMatrixScopedAsync(long? brandId, long? productId)
    {
        using (_session.BeginAdminScope())
        {
            return await _goodsService.GetPriceMatrixContextAsync(brandId, productId);
        }
    }

    private async Task ExecuteScopedAsync(Func<Task> action, string successMessage)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await action();
            }

            await LoadAsync();
            FeedbackBar.Show(FeedbackLevel.Success, successMessage, autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"操作失败：{ex.Message}");
        }
    }

    private sealed class ComboGridRow(ProductView product)
    {
        public ProductView Product { get; } = product;
        public string Barcode => Product.Barcode;
        public string Name => Product.Name;
        public string BrandName => string.IsNullOrWhiteSpace(Product.BrandName) ? string.Empty : Product.BrandName;
        public decimal SalePrice => Product.SalePrice;
        public decimal Stock => Product.Stock;
        public string StatusText => string.Equals(Product.Status, Domain.Goods.Product.StatusSale, StringComparison.OrdinalIgnoreCase) ? "在售" : "停售";
    }
}
