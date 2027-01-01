using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Goods;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.2 商品资料与价格矩阵主工作区页（遵循 D-031 全局统一模糊搜索契约，复用 GoodsManagementService）。
/// </summary>
public partial class GoodsManagementPage : UserControl, IAdminPage
{
    private readonly GoodsManagementService _goodsService;
    private readonly InventoryManagementService? _inventoryService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private GoodsCatalogView _catalog = new([], [], []);
    private long? _selectedBrandId;
    private long? _selectedCategoryId;
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public GoodsManagementPage(
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore,
        InventoryManagementService? inventoryService = null)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _inventoryService = inventoryService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFilteredProducts(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFilteredProducts(); };
        CategoryFilterBox.SearchSubmitted += BindCategoryList;
        CategoryFilterBox.Cleared += BindCategoryList;
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadCatalogAsync();

        DataGridRowInteractions.Attach(
            ProductsGrid,
            item =>
            {
                if (CanEdit && item is ProductGridRow row)
                {
                    _ = EditProductAsync(row.Product);
                }
            },
            item =>
            {
                if (!CanEdit || item is not ProductGridRow row) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("编辑", () => _ = EditProductAsync(row.Product)),
                    DataGridRowInteractions.CreateItem(row.ToggleText, () => _ = ToggleProductAsync(row.Product)),
                    DataGridRowInteractions.CreateSeparator(),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteProductAsync(row.Product), isDanger: true));
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadCatalogAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyGoodsList;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new GoodsManagementPageState(
            KeywordBox.Text.Trim(),
            _selectedBrandId,
            _selectedCategoryId,
            StatusCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage()
    {
        Pager.PageChanged -= OnPageChanged;
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<GoodsManagementPageState>(PageKey);
        if (saved is null)
        {
            return;
        }

        _suppressFilters = true;
        KeywordBox.Text = saved.Keyword;
        _selectedBrandId = saved.BrandId;
        _selectedCategoryId = saved.CategoryId;
        StatusCombo.SelectedIndex = Math.Clamp(saved.StatusFilterIndex, 0, 2);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _suppressFilters = false;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.GoodsView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.GoodsEdit);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled =
            TemplateGoodsButton.IsEnabled = ExportGoodsButton.IsEnabled = CanView;
        AddProductButton.IsEnabled = ImportGoodsButton.IsEnabled =
            AddCategoryButton.IsEnabled = EditCategoryButton.IsEnabled = DeleteCategoryButton.IsEnabled = CanEdit;
    }

    private async Task LoadCatalogAsync()
    {
        GridStateOverlay.ShowLoading("正在加载商品资料...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _catalog = await _goodsService.GetCatalogAsync();
            }

            BindBrandFilterCombo();
            BindCategoryList();
            BindFilteredProducts();
        }
        catch (BusinessException ex)
        {
            ProductsGrid.ItemsSource = Array.Empty<ProductGridRow>();
            GridStateOverlay.ShowError("无法加载商品资料", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            ProductsGrid.ItemsSource = Array.Empty<ProductGridRow>();
            GridStateOverlay.ShowError("加载商品资料失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindBrandFilterCombo()
    {
        _suppressFilters = true;
        var items = new List<BrandOption> { new(null, "全部品牌") };
        items.AddRange(_catalog.Brands.Select(b => new BrandOption(b.Id, b.Name)));
        BrandFilterCombo.ItemsSource = items;
        var selected = items.FirstOrDefault(x => x.Id == _selectedBrandId) ?? items[0];
        BrandFilterCombo.SelectedItem = selected;
        _suppressFilters = false;
    }

    private void BindCategoryList()
    {
        _suppressFilters = true;
        var kw = CategoryFilterBox.Text.Trim();
        var items = new List<CategoryNavItem>
        {
            new(null, "全部分类", _catalog.Products.Count, null)
        };
        foreach (var cat in _catalog.Categories)
        {
            if (string.IsNullOrWhiteSpace(kw) || cat.Name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                var prefix = cat.ParentId > 0 ? "  └ " : "";
                items.Add(new CategoryNavItem(cat.Id, $"{prefix}{cat.Name}", cat.GoodsCount, cat));
            }
        }

        CategoryList.ItemsSource = items;
        var selected = items.FirstOrDefault(x => x.Id == _selectedCategoryId) ?? items[0];
        CategoryList.SelectedItem = selected;
        _suppressFilters = false;
    }

    private void BindFilteredProducts()
    {
        var kw = KeywordBox.Text.Trim();
        var statusIndex = StatusCombo.SelectedIndex;

        IEnumerable<ProductView> query = _catalog.Products;
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.Barcode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.MnemonicCode) && x.MnemonicCode.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(x.BrandName) && x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(x.CategoryName) && x.CategoryName.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        if (_selectedBrandId.HasValue)
        {
            query = query.Where(x => x.BrandId == _selectedBrandId.Value);
        }

        if (_selectedCategoryId.HasValue)
        {
            // DEF-005: 按父分类筛选时递归包含全部下级子分类商品（对齐旧版 getAllSubId）
            var catIds = CollectSubCategoryIds(_selectedCategoryId.Value);
            query = query.Where(x => x.CategoryId.HasValue && catIds.Contains(x.CategoryId.Value));
        }

        if (statusIndex == 1)
        {
            query = query.Where(x => string.Equals(x.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase));
        }
        else if (statusIndex == 2)
        {
            query = query.Where(x => !string.Equals(x.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new ProductGridRow(x))
            .ToList();

        ProductsGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无商品数据", "可调整筛选条件或点击“新增”创建商品档案。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private HashSet<long> CollectSubCategoryIds(long rootId)
    {
        var result = new HashSet<long> { rootId };
        var queue = new Queue<long>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var child in _catalog.Categories.Where(c => c.ParentId == cur))
            {
                if (result.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }
        return result;
    }

    private void OnDropdownFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _selectedBrandId = (BrandFilterCombo.SelectedItem as BrandOption)?.Id;
        _currentPage = 1;
        BindFilteredProducts();
    }

    private void OnCategorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _selectedCategoryId = (CategoryList.SelectedItem as CategoryNavItem)?.Id;
        _currentPage = 1;
        BindFilteredProducts();
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindFilteredProducts();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        BindFilteredProducts();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _suppressFilters = true;
        KeywordBox.Text = string.Empty;
        CategoryFilterBox.Text = string.Empty;
        _selectedBrandId = null;
        _selectedCategoryId = null;
        StatusCombo.SelectedIndex = 0;
        if (BrandFilterCombo.Items.Count > 0) BrandFilterCombo.SelectedIndex = 0;
        _suppressFilters = false;
        BindCategoryList();
        _currentPage = 1;
        BindFilteredProducts();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置商品筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadCatalogAsync();

    // ---------- 商品 CRUD ----------

    private async void OnAddProductClick(object sender, RoutedEventArgs e)
    {
        var editor = new ProductEditorWindow(
            _catalog.Brands,
            _catalog.Categories,
            null,
            LoadPriceMatrixScopedAsync,
            QuickAddBrandFromEditorAsync,
            QuickAddCategoryFromEditorAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(async () =>
        {
            var productId = await _goodsService.AddProductAsync(editor.Request);
            if (editor.HasStockChanged && _inventoryService is not null)
            {
                await _inventoryService.ManualAdjustAsync(
                    new ManualAdjustRequest(productId, editor.TargetStock, "新建商品初始化库存"));
            }
        }, "商品及价格矩阵已新增。");
    }

    private async void OnEditProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要修改的商品。", autoHide: true);
            return;
        }

        await EditProductAsync(row.Product);
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ProductGridRow row)
        {
            await EditProductAsync(row.Product);
        }
    }

    private async Task EditProductAsync(ProductView product)
    {
        var editor = new ProductEditorWindow(
            _catalog.Brands,
            _catalog.Categories,
            product,
            LoadPriceMatrixScopedAsync,
            QuickAddBrandFromEditorAsync,
            QuickAddCategoryFromEditorAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(async () =>
        {
            await _goodsService.UpdateProductAsync(product.Id, editor.UpdateRequest);
            if (editor.HasStockChanged && _inventoryService is not null)
            {
                await _inventoryService.ManualAdjustAsync(
                    new ManualAdjustRequest(product.Id, editor.TargetStock, "商品编辑手工改库存"));
            }
        }, $"商品「{product.Name}」已更新。");
    }

    private async Task<(IReadOnlyList<ProductBrandView> Brands, long? CreatedBrandId)> QuickAddBrandFromEditorAsync(Window owner)
    {
        IReadOnlyList<MemberLevelView> levels;
        using (_session.BeginAdminScope())
        {
            levels = await _goodsService.ListMemberLevelsAsync();
        }

        var brandEditor = new BrandEditorWindow(
            null,
            levels,
            quickAddLevel: async w =>
            {
                var levelDlg = new MemberLevelEditorWindow(null) { Owner = w };
                if (levelDlg.ShowDialog() != true)
                {
                    using (_session.BeginAdminScope())
                    {
                        return (await _goodsService.ListMemberLevelsAsync(), (string?)null);
                    }
                }

                using (_session.BeginAdminScope())
                {
                    await _goodsService.UpsertMemberLevelAsync(levelDlg.Request);
                    var refreshed = await _goodsService.ListMemberLevelsAsync();
                    return (refreshed, (string?)levelDlg.Request.LevelCode.Trim().ToUpperInvariant());
                }
            },
            manageLevels: async w =>
            {
                var manageDlg = new MemberLevelManageWindow(_goodsService, _session) { Owner = w };
                manageDlg.ShowDialog();
                using (_session.BeginAdminScope())
                {
                    return await _goodsService.ListMemberLevelsAsync();
                }
            })
        {
            Owner = owner
        };

        if (brandEditor.ShowDialog() != true)
        {
            return (_catalog.Brands, null);
        }

        long createdId;
        using (_session.BeginAdminScope())
        {
            createdId = await _goodsService.AddBrandAsync(brandEditor.CreateRequest);
            await _goodsService.SetBrandPricingAsync(createdId, brandEditor.PricingRequest);
            _catalog = await _goodsService.GetCatalogAsync();
        }

        BindBrandFilterCombo();
        return (_catalog.Brands, createdId);
    }

    private async Task<(IReadOnlyList<ProductCategoryView> Categories, long? CreatedCategoryId)> QuickAddCategoryFromEditorAsync(Window owner)
    {
        var categoryEditor = new CategoryEditorWindow(null) { Owner = owner };
        if (categoryEditor.ShowDialog() != true)
        {
            return (_catalog.Categories, null);
        }

        long createdId;
        using (_session.BeginAdminScope())
        {
            createdId = await _goodsService.AddCategoryAsync(categoryEditor.CreateRequest);
            _catalog = await _goodsService.GetCatalogAsync();
        }

        BindCategoryList();
        return (_catalog.Categories, createdId);
    }

    private async Task<PriceMatrixContext> LoadPriceMatrixScopedAsync(long? brandId, long? productId)
    {
        using (_session.BeginAdminScope())
        {
            return await _goodsService.GetPriceMatrixContextAsync(brandId, productId);
        }
    }

    private async void OnToggleProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要上下架的商品。", autoHide: true);
            return;
        }

        await ToggleProductAsync(row.Product);
    }

    private async void OnToggleRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ProductGridRow row)
        {
            await ToggleProductAsync(row.Product);
        }
    }

    private async Task ToggleProductAsync(ProductView product)
    {
        var nextStatus = string.Equals(product.Status, Product.StatusSale, StringComparison.OrdinalIgnoreCase)
            ? Product.StatusDisabled
            : Product.StatusSale;
        var label = nextStatus == Product.StatusSale ? "上架（在售）" : "下架（停售）";
        await ExecuteScopedAsync(() => _goodsService.SetProductStatusAsync(product.Id, nextStatus), $"商品「{product.Name}」已改为{label}。");
    }

    private async void OnDeleteProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要删除的商品。", autoHide: true);
            return;
        }

        await DeleteProductAsync(row.Product);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ProductGridRow row)
        {
            await DeleteProductAsync(row.Product);
        }
    }

    private async Task DeleteProductAsync(ProductView product)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认",
                $"确认删除商品「{product.Name}」？此操作不可撤销。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await ExecuteScopedAsync(() => _goodsService.RemoveProductAsync(product.Id), $"商品「{product.Name}」已删除。");
    }

    private void OnComboItemsClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择套餐商品。", autoHide: true);
            return;
        }

        using (_session.BeginAdminScope())
        {
            new ComboEditorWindow(_goodsService, row.Product)
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }

        FeedbackBar.Show(FeedbackLevel.Info, "套餐子品维护窗口已关闭。", autoHide: true);
    }

    // ---------- 分类 CRUD ----------

    private async void OnAddCategoryClick(object sender, RoutedEventArgs e)
    {
        var editor = new CategoryEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(() => _goodsService.AddCategoryAsync(editor.CreateRequest), "商品分类已新增。");
    }

    private async void OnEditCategoryClick(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryNavItem item || item.Category is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先在左侧选择具体分类。", autoHide: true);
            return;
        }

        var editor = new CategoryEditorWindow(item.Category) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(() => _goodsService.UpdateCategoryAsync(item.Category.Id, editor.UpdateRequest), "商品分类已更新。");
    }

    private async void OnDeleteCategoryClick(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryNavItem item || item.Category is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先在左侧选择要删除的分类。", autoHide: true);
            return;
        }

        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认",
                $"确认删除分类「{item.Category.Name}」吗？若存在子分类或关联商品将被拒绝。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await ExecuteScopedAsync(async () =>
        {
            await _goodsService.RemoveCategoryAsync(item.Category.Id);
            if (_selectedCategoryId == item.Category.Id) _selectedCategoryId = null;
        }, $"分类「{item.Category.Name}」已删除。");
    }

    private async void OnDownloadTemplateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "下载商品导入模板",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"商品导入模板_{DateTime.Now:yyyyMMdd}.xlsx"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            GoodsExportView view;
            using (_session.BeginAdminScope())
            {
                view = await _goodsService.BuildExportTemplateAsync();
            }

            GoodsXlsx.Write(dialog.FileName, view, includeDropdowns: true);
            FeedbackBar.Show(FeedbackLevel.Success, "商品导入模板已保存。", autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"模板导出失败：{ex.Message}");
        }
    }

    private async void OnExportGoodsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出商品资料与价格矩阵",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = $"商品资料导出_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            GoodsExportView view;
            using (_session.BeginAdminScope())
            {
                view = await _goodsService.ExportGoodsAsync();
            }

            GoodsXlsx.Write(dialog.FileName, view, includeDropdowns: false);
            FeedbackBar.Show(FeedbackLevel.Success, $"已导出 {view.Rows.Count} 条商品资料。", autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"商品导出失败：{ex.Message}");
        }
    }

    private async void OnImportGoodsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择商品导入 Excel 文件",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var rows = GoodsXlsx.ReadImportRows(dialog.FileName);
            if (rows.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "导入文件中没有有效商品数据。", autoHide: true);
                return;
            }

            GoodsImportResult result;
            using (_session.BeginAdminScope())
            {
                result = await _goodsService.ImportGoodsAsync(rows);
            }

            await LoadCatalogAsync();
            var msg = $"导入完成：新增 {result.CreatedCount} 条，更新 {result.UpdatedCount} 条，跳过 {result.SkippedCount} 条。";
            FeedbackBar.Show(result.Errors.Count > 0 ? FeedbackLevel.Warning : FeedbackLevel.Success, msg, autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"商品导入失败：{ex.Message}");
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

            await LoadCatalogAsync();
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

    private sealed record BrandOption(long? Id, string Name);

    private sealed record CategoryNavItem(long? Id, string DisplayLabel, int Count, ProductCategoryView? Category)
    {
        public string CountBadge => Count > 0 ? Count.ToString() : string.Empty;
    }

    private sealed class ProductGridRow
    {
        private static readonly SolidColorBrush SaleBg = Freeze("#ECFDF5");
        private static readonly SolidColorBrush SaleFg = Freeze("#059669");
        private static readonly SolidColorBrush OffBg = Freeze("#FEF2F2");
        private static readonly SolidColorBrush OffFg = Freeze("#DC2626");

        private static SolidColorBrush Freeze(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public ProductGridRow(ProductView product)
        {
            Product = product;
            var onSale = string.Equals(product.Status, Domain.Goods.Product.StatusSale, StringComparison.OrdinalIgnoreCase);
            StatusText = onSale ? "在售" : "停售";
            StatusBackground = onSale ? SaleBg : OffBg;
            StatusForeground = onSale ? SaleFg : OffFg;
            ToggleText = onSale ? "下架" : "上架";
            ComboBadge = product.IsCombo ? "套餐" : string.Empty;
        }

        public ProductView Product { get; }
        public string Barcode => Product.Barcode;
        public string Name => Product.Name;
        public string BrandName => string.IsNullOrWhiteSpace(Product.BrandName) ? string.Empty : Product.BrandName;
        public string CategoryName => string.IsNullOrWhiteSpace(Product.CategoryName) ? string.Empty : Product.CategoryName;
        public decimal SalePrice => Product.SalePrice;
        public decimal PurchasePrice => Product.PurchasePrice;
        public decimal Stock => Product.Stock;
        public string StatusText { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
        public string ToggleText { get; }
        public string ComboBadge { get; }
    }
}
