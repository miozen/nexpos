using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public partial class BenefitTierPage : UserControl, IAdminPage
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<BrandBenefitTierDto> _allItems = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public BenefitTierPage(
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
            TiersGrid,
            item => { if (CanEdit && item is BenefitTierGridRow r) OpenEditor(r.Source); },
            item =>
            {
                if (item is not BenefitTierGridRow r) return null;
                var items = new List<MenuItem>();
                if (CanEdit) items.Add(DataGridRowInteractions.CreateItem("编辑", () => OpenEditor(r.Source)));
                if (CanEdit) items.Add(DataGridRowInteractions.CreateItem("删除", () => _ = DeleteAsync(r.Source)));
                return items.Count > 0 ? DataGridRowInteractions.CreateMenu(items.ToArray()) : null;
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadBrandsAsync();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyBenefitTiers;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.MemberEdit) || _session.HasAdminPermission(PermissionCatalog.MemberAdd);

    private void ApplyPermissions()
    {
        AddButton.IsEnabled = CanEdit;
    }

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
        GridStateOverlay.ShowLoading("正在加载权益档位...");
        try
        {
            var brandId = (BrandFilterCombo.SelectedItem as ComboBoxItem)?.Tag as long?;
            if (brandId == 0L) brandId = null;
            var type = (TypeFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string;

            using (_session.BeginAdminScope())
            {
                _allItems = await _assetService.ListBenefitTiersAsync(KeywordBox.Text.Trim(), brandId, type);
            }

            BindPage();
        }
        catch (Exception ex)
        {
            TiersGrid.ItemsSource = Array.Empty<BenefitTierGridRow>();
            GridStateOverlay.ShowError("加载权益档位失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void BindPage()
    {
        var total = _allItems.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);
        var pageItems = _allItems.Skip((_currentPage - 1) * _pageSize).Take(_pageSize).Select(x => new BenefitTierGridRow(x)).ToList();
        TiersGrid.ItemsSource = pageItems;
        Pager.Update(_currentPage, _pageSize, total);

        if (pageItems.Count == 0)
            GridStateOverlay.ShowEmpty("暂无权益档位", "点击右上角「新增」配置品牌数量权益或目标升级档位。");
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
        if (sender is FrameworkElement { DataContext: BenefitTierGridRow row })
        {
            OpenEditor(row.Source);
        }
    }

    private void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BenefitTierGridRow row })
        {
            _ = DeleteAsync(row.Source);
        }
    }

    private void OpenEditor(BrandBenefitTierDto? existing)
    {
        var win = new BenefitTierEditorWindow(_assetService, _goodsService, _session, existing)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "已新增权益档位。" : "已更新权益档位。");
            _ = LoadAsync();
        }
    }

    private async Task DeleteAsync(BrandBenefitTierDto tier)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认", $"确定删除权益档位【{tier.Name}】吗？", "确认删除", isDanger: true))
            return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _assetService.DeleteBenefitTierAsync(tier.Id);
            }
            FeedbackBar.Show(FeedbackLevel.Success, $"已删除档位【{tier.Name}】。");
            await LoadAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除权益档位失败：{ex.Message}");
        }
    }

    private sealed class BenefitTierGridRow
    {
        public BenefitTierGridRow(BrandBenefitTierDto source) => Source = source;
        public BrandBenefitTierDto Source { get; }
        public string BrandName => Source.BrandName;
        public string Name => Source.Name;
        public string BenefitTypeText => Source.BenefitTypeText;
        public string TargetQuantityText => Source.BenefitType == BrandBenefitTier.TypeQuantity ? $"{Source.TargetQuantity:0.##} 件" : string.Empty;
        public string TargetAmountText => Source.BenefitType == BrandBenefitTier.TypeTarget ? $"¥{Source.TargetAmount:0.00}" : string.Empty;
        public string SalePriceText => Source.SalePrice > 0m ? $"¥{Source.SalePrice:0.00}" : string.Empty;
        public string UpgradeLevelName => Source.UpgradeLevelName;
        public string EnabledText => Source.Enabled ? "启用" : "停用";
    }
}
