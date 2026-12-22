using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.2 品牌管理与品牌会员等级双栏工作区页（D-021 / D-031 / D-032 方案 A）。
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
        SearchButton.IsEnabled = RefreshButton.IsEnabled = RefreshLevelButton.IsEnabled = CanView;
        AddBrandButton.IsEnabled = AddLevelButton.IsEnabled = CanEdit;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载品牌与会员等级...");
        try
        {
            using (_session.BeginAdminScope())
            {
                var catalog = await _goodsService.GetCatalogAsync();
                _allBrands = catalog.Brands.ToList();
                _allLevels = (await _goodsService.ListMemberLevelsAsync()).ToList();
            }

            _levelNameMap = _allLevels.ToDictionary(
                x => x.LevelCode,
                x => x.DisplayName,
                StringComparer.OrdinalIgnoreCase);

            LevelsGrid.ItemsSource = _allLevels.Select(x => new LevelGridRow(x)).ToList();
            BindBrands();
        }
        catch (BusinessException ex)
        {
            BrandsGrid.ItemsSource = Array.Empty<BrandGridRow>();
            GridStateOverlay.ShowError("无法加载品牌档案", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            BrandsGrid.ItemsSource = Array.Empty<BrandGridRow>();
            GridStateOverlay.ShowError("加载品牌档案失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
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
            GridStateOverlay.ShowEmpty("暂无品牌数据", "点击“新增品牌”建立品牌档案及开放等级定价策略。");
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

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        KeywordBox.Text = string.Empty;
        _currentPage = 1;
        BindBrands();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    // ---------- 品牌管理 ----------

    private async void OnAddBrandClick(object sender, RoutedEventArgs e)
    {
        var editor = new BrandEditorWindow(null, _allLevels) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;

        await ExecuteScopedAsync(async () =>
        {
            var brandId = await _goodsService.AddBrandAsync(editor.CreateRequest);
            await _goodsService.SetBrandPricingAsync(brandId, editor.PricingRequest);
        }, "品牌已新增。");
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有编辑商品资料的权限。", autoHide: true);
            return;
        }

        if (sender is Button btn && btn.DataContext is BrandGridRow row)
        {
            var editor = new BrandEditorWindow(row.Brand, _allLevels) { Owner = Window.GetWindow(this) };
            if (editor.ShowDialog() != true) return;

            await ExecuteScopedAsync(async () =>
            {
                await _goodsService.UpdateBrandAsync(row.Brand.Id, editor.UpdateRequest);
                await _goodsService.SetBrandPricingAsync(row.Brand.Id, editor.PricingRequest);
            }, $"品牌「{row.Brand.Name}」已更新。");
        }
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有删除商品资料的权限。", autoHide: true);
            return;
        }

        if (sender is not Button btn || btn.DataContext is not BrandGridRow row) return;

        if (MessageBox.Show($"确认删除品牌「{row.Brand.Name}」吗？若该品牌下仍有商品将被拒绝删除。", "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await ExecuteScopedAsync(() => _goodsService.RemoveBrandAsync(row.Brand.Id), $"品牌「{row.Brand.Name}」已删除。");
    }

    // ---------- 品牌会员等级（行内编辑/删除，启停收口至编辑弹窗） ----------

    private async void OnAddLevelClick(object sender, RoutedEventArgs e)
    {
        var editor = new MemberLevelEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;
        await ExecuteScopedAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), "品牌会员等级已新增。");
    }

    private async void OnEditLevelRowClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有编辑品牌会员等级的权限。", autoHide: true);
            return;
        }

        if (sender is not Button btn || btn.DataContext is not LevelGridRow row) return;

        var editor = new MemberLevelEditorWindow(row.Level) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;
        await ExecuteScopedAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), $"品牌会员等级「{editor.Request.DisplayName}」已更新。");
    }

    private async void OnDeleteLevelRowClick(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有删除品牌会员等级的权限。", autoHide: true);
            return;
        }

        if (sender is not Button btn || btn.DataContext is not LevelGridRow row) return;

        if (MessageBox.Show($"确认删除品牌会员等级「{row.Level.DisplayName}」吗？已被品牌开放或商品引用时将拒绝删除。", "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await ExecuteScopedAsync(() => _goodsService.RemoveMemberLevelAsync(row.Level.Id), $"品牌会员等级「{row.Level.DisplayName}」已删除。");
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

    private sealed class LevelGridRow
    {
        private static readonly SolidColorBrush EnabledBg = new((Color)ColorConverter.ConvertFromString("#ECFDF5"));
        private static readonly SolidColorBrush EnabledFg = new((Color)ColorConverter.ConvertFromString("#059669"));
        private static readonly SolidColorBrush DisabledBg = new((Color)ColorConverter.ConvertFromString("#FEF2F2"));
        private static readonly SolidColorBrush DisabledFg = new((Color)ColorConverter.ConvertFromString("#DC2626"));

        public LevelGridRow(MemberLevelView level)
        {
            Level = level;
            StatusText = level.Enabled ? "启用" : "停用";
            StatusBackground = level.Enabled ? EnabledBg : DisabledBg;
            StatusForeground = level.Enabled ? EnabledFg : DisabledFg;
        }

        public MemberLevelView Level { get; }
        public string LevelCode => Level.LevelCode;
        public string DisplayName => Level.DisplayName;
        public string StatusText { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
    }
}
