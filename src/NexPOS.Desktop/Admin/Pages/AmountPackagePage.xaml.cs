using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public partial class AmountPackagePage : UserControl, IAdminPage
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<BrandAmountPackageDto> _allItems = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public AmountPackagePage(
        MemberAssetBenefitService assetService,
        GoodsManagementService goodsService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _assetService = assetService;
        _goodsService = goodsService;
        _session = session;
        _stateStore = stateStore;

        KeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = LoadAsync(); };
        KeywordBox.Cleared += () => { _currentPage = 1; _ = LoadAsync(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            PackagesGrid,
            item => { if (CanEdit && item is AmountPackageGridRow r) OpenEditor(r.Source); },
            item =>
            {
                if (item is not AmountPackageGridRow r || !CanEdit) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("编辑", () => OpenEditor(r.Source)),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteAsync(r.Source)));
            });

        Loaded += async (_, _) =>
        {
            AddButton.IsEnabled = CanEdit;
            await LoadBrandsAsync();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyAmountPackages;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.MemberEdit) || _session.HasAdminPermission(PermissionCatalog.MemberAdd);

    private async Task LoadBrandsAsync()
    {
        _suppressFilters = true;
        try
        {
            using (_session.BeginAdminScope())
            {
                var brands = (await _goodsService.GetCatalogAsync()).Brands;
                BrandFilterCombo.Items.Clear();
                BrandFilterCombo.Items.Add(new ComboBoxItem { Content = "全部品牌", Tag = 0L, IsSelected = true });
                foreach (var b in brands)
                {
                    BrandFilterCombo.Items.Add(new ComboBoxItem { Content = b.Name, Tag = b.Id });
                }
                BrandFilterCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressFilters = false;
        }
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载金额权益包...");
        try
        {
            var brandId = (BrandFilterCombo.SelectedItem as ComboBoxItem)?.Tag as long?;
            if (brandId == 0L) brandId = null;

            using (_session.BeginAdminScope())
            {
                _allItems = await _assetService.ListAmountPackagesAsync(KeywordBox.Text.Trim(), brandId);
            }

            BindPage();
        }
        catch (Exception ex)
        {
            PackagesGrid.ItemsSource = Array.Empty<AmountPackageGridRow>();
            GridStateOverlay.ShowError("加载金额权益包失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void BindPage()
    {
        var total = _allItems.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);
        var pageItems = _allItems.Skip((_currentPage - 1) * _pageSize).Take(_pageSize).Select(x => new AmountPackageGridRow(x)).ToList();
        PackagesGrid.ItemsSource = pageItems;
        Pager.Update(_currentPage, _pageSize, total);

        if (pageItems.Count == 0)
            GridStateOverlay.ShowEmpty("暂无金额权益包", "点击右上角「新增」配置品牌预存金额提货包。");
        else
            GridStateOverlay.Hide();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _currentPage = 1;
        _ = LoadAsync();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) { _currentPage = 1; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void OnPageChanged(int page, int pageSize) { _currentPage = page; _pageSize = pageSize; BindPage(); }
    private void OnAddClick(object sender, RoutedEventArgs e) => OpenEditor(null);

    private void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmountPackageGridRow row }) OpenEditor(row.Source);
    }

    private void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmountPackageGridRow row }) _ = DeleteAsync(row.Source);
    }

    private void OpenEditor(BrandAmountPackageDto? existing)
    {
        var win = new AmountPackageEditorWindow(_assetService, _goodsService, _session, existing)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "已新增金额权益包。" : "已更新金额权益包。");
            _ = LoadAsync();
        }
    }

    private async Task DeleteAsync(BrandAmountPackageDto pkg)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认", $"确定删除金额权益包【{pkg.Name}】吗？", "确认删除", isDanger: true))
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.DeleteAmountPackageAsync(pkg.Id);
            }
            FeedbackBar.Show(FeedbackLevel.Success, $"已删除金额权益包【{pkg.Name}】。");
            await LoadAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除金额权益包失败：{ex.Message}");
        }
    }

    private sealed class AmountPackageGridRow
    {
        public AmountPackageGridRow(BrandAmountPackageDto source) => Source = source;
        public BrandAmountPackageDto Source { get; }
        public string BrandName => Source.BrandName;
        public string Name => Source.Name;
        public decimal FaceAmount => Source.FaceAmount;
        public decimal SalePrice => Source.SalePrice;
        public int SortOrder => Source.SortOrder;
        public string EnabledText => Source.Enabled ? "启用" : "停用";
        public string Remark => Source.Remark ?? string.Empty;
    }
}
