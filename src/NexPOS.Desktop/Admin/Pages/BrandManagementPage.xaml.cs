using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.2 品牌管理单栏工作区页（D-021 / D-031 / D-032 / D-033）：
/// 会员等级在品牌编辑弹窗内支持新增与管理，与 R3.9 字典管理共享 member_level 表联动。
/// </summary>
public partial class BrandManagementPage : UserControl, IAdminPage
{
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<ProductBrandView> _allBrands = [];
    private List<MemberLevelView> _allLevels = [];
    private Dictionary<string, string> _levelNameMap = new(StringComparer.OrdinalIgnoreCase);
    private int _currentPage = 1;
    private int _pageSize = 50;

    public BrandManagementPage(
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindBrands(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindBrands(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            BrandsGrid,
            item =>
            {
                if (CanEdit && item is BrandGridRow row)
                {
                    _ = EditBrandAsync(row.Brand);
                }
            },
            item =>
            {
                if (!CanEdit || item is not BrandGridRow row) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("编辑", () => _ = EditBrandAsync(row.Brand)),
                    DataGridRowInteractions.CreateSeparator(),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteBrandAsync(row.Brand), isDanger: true));
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyGoodsBrand;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new BrandManagementPageState(KeywordBox.Text.Trim(), _currentPage, _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<BrandManagementPageState>(PageKey);
        if (saved is null) return;
        KeywordBox.Text = saved.Keyword;
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.GoodsView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.GoodsEdit);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
        AddBrandButton.IsEnabled = CanEdit;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载品牌资料...");
        try
        {
            using (_session.BeginAdminScope())
            {
                var catalog = await _goodsService.GetCatalogAsync();
                _allBrands = catalog.Brands.ToList();
                _allLevels = (await _goodsService.ListMemberLevelsAsync()).ToList();
            }

            RebuildLevelMap();
            BindBrands();
        }
        catch (BusinessException ex)
        {
            BrandsGrid.ItemsSource = Array.Empty<BrandGridRow>();
            GridStateOverlay.ShowError("无法加载品牌资料", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            BrandsGrid.ItemsSource = Array.Empty<BrandGridRow>();
            GridStateOverlay.ShowError("加载品牌资料失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void RebuildLevelMap()
    {
        _levelNameMap = _allLevels.ToDictionary(
            x => x.LevelCode,
            x => x.DisplayName,
            StringComparer.OrdinalIgnoreCase);
    }

    private void BindBrands()
    {
        var kw = KeywordBox.Text.Trim();
        var mapped = _allBrands.Select(b => new BrandGridRow(b, FormatOpenLevelNames(b.LevelCodes))).ToList();
        IEnumerable<BrandGridRow> query = mapped;
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.Description.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.LevelNamesText.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.Brand.LevelCodes) && x.Brand.LevelCodes.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        var filtered = query.ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .ToList();

        BrandsGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无品牌数据", "点击“新增”建立品牌档案及开放会员等级定价策略。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private string FormatOpenLevelNames(string? levelCodes)
    {
        if (string.IsNullOrWhiteSpace(levelCodes))
        {
            return string.Empty;
        }

        var parts = levelCodes
            .Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(code => _levelNameMap.TryGetValue(code, out var displayName) ? displayName : code);
        return string.Join("、", parts);
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindBrands();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        BindBrands();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    // ---------- 品牌编辑与等级联动 ----------

    private async Task<(IReadOnlyList<MemberLevelView> Levels, string? AddedCode)> QuickAddLevelAsync(Window owner)
    {
        var levelEditor = new MemberLevelEditorWindow(null) { Owner = owner };
        if (levelEditor.ShowDialog() != true)
        {
            return (_allLevels, null);
        }

        using (_session.BeginAdminScope())
        {
            await _goodsService.UpsertMemberLevelAsync(levelEditor.Request);
            _allLevels = (await _goodsService.ListMemberLevelsAsync()).ToList();
        }

        RebuildLevelMap();
        return (_allLevels, levelEditor.Request.LevelCode);
    }

    private async Task<IReadOnlyList<MemberLevelView>> ManageLevelsAsync(Window owner)
    {
        var dialog = new MemberLevelManageWindow(_goodsService, _session) { Owner = owner };
        dialog.ShowDialog();
        using (_session.BeginAdminScope())
        {
            _allLevels = (await _goodsService.ListMemberLevelsAsync()).ToList();
        }

        RebuildLevelMap();
        BindBrands();
        return _allLevels;
    }

    private async void OnAddBrandClick(object sender, RoutedEventArgs e)
    {
        var editor = new BrandEditorWindow(null, _allLevels, QuickAddLevelAsync, ManageLevelsAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(async () =>
        {
            var brandId = await _goodsService.AddBrandAsync(editor.CreateRequest);
            await _goodsService.SetBrandPricingAsync(brandId, editor.PricingRequest);
        }, "品牌已新增。");
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is BrandGridRow row)
        {
            await EditBrandAsync(row.Brand);
        }
    }

    private async Task EditBrandAsync(ProductBrandView brand)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有编辑商品资料的权限。", autoHide: true);
            return;
        }

        var editor = new BrandEditorWindow(brand, _allLevels, QuickAddLevelAsync, ManageLevelsAsync)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(async () =>
        {
            await _goodsService.UpdateBrandAsync(brand.Id, editor.UpdateRequest);
            await _goodsService.SetBrandPricingAsync(brand.Id, editor.PricingRequest);
        }, $"品牌「{brand.Name}」已更新。");
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is BrandGridRow row)
        {
            await DeleteBrandAsync(row.Brand);
        }
    }

    private async Task DeleteBrandAsync(ProductBrandView brand)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有删除商品资料的权限。", autoHide: true);
            return;
        }

        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认",
                $"确认删除品牌「{brand.Name}」吗？若该品牌下仍有商品将被拒绝删除。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await ExecuteScopedAsync(() => _goodsService.RemoveBrandAsync(brand.Id), $"品牌「{brand.Name}」已删除。");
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

    private sealed class BrandGridRow(ProductBrandView brand, string levelNamesText)
    {
        public ProductBrandView Brand { get; } = brand;
        public string Name => Brand.Name;
        public string Description => string.IsNullOrWhiteSpace(Brand.Description) ? string.Empty : Brand.Description;
        public int GoodsCount => Brand.GoodsCount;
        public string CouponModeText => Brand.CouponEnabled ? "开启" : "关闭";
        public string LevelNamesText { get; } = levelNamesText;
    }
}
