using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop;

public partial class GoodsManagementWindow : Window
{
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _currentUser;

    public GoodsManagementWindow(GoodsManagementService goodsService, CurrentUserSession currentUser)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _currentUser = currentUser;
        Loaded += async (_, _) => await LoadAsync();
    }

    private bool CanEdit => _currentUser.HasPermission(PermissionCatalog.GoodsEdit);

    private async Task LoadAsync()
    {
        ApplyEditPermission();
        try
        {
            var catalog = await _goodsService.GetCatalogAsync();
            BrandsGrid.ItemsSource = catalog.Brands;
            CategoriesGrid.ItemsSource = catalog.Categories;
            ProductsGrid.ItemsSource = catalog.Products;
            LevelsGrid.ItemsSource = await _goodsService.ListMemberLevelsAsync();
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private void ApplyEditPermission()
    {
        var edit = CanEdit;
        AddProductButton.IsEnabled = edit;
        EditProductButton.IsEnabled = edit;
        ToggleProductButton.IsEnabled = edit;
        DeleteProductButton.IsEnabled = edit;
        ComboButton.IsEnabled = edit;
        AddLevelButton.IsEnabled = edit;
        EditLevelButton.IsEnabled = edit;
        ToggleLevelButton.IsEnabled = edit;
        DeleteLevelButton.IsEnabled = edit;
        AddBrandButton.IsEnabled = edit;
        EditBrandButton.IsEnabled = edit;
        DeleteBrandButton.IsEnabled = edit;
        AddCategoryButton.IsEnabled = edit;
        EditCategoryButton.IsEnabled = edit;
        DeleteCategoryButton.IsEnabled = edit;
    }

    private async Task RunAsync(Func<Task> action, string successMessage)
    {
        try
        {
            await action();
            await LoadAsync();
            StatusText.Text = successMessage;
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"操作失败：{ex.Message}";
        }
    }

    // ---------- 商品 ----------

    private async void OnProductSearchClick(object sender, RoutedEventArgs e)
        => await SearchProductsAsync();

    private async void OnProductSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await SearchProductsAsync();
        }
    }

    private async Task SearchProductsAsync()
    {
        try
        {
            ProductsGrid.ItemsSource = await _goodsService.SearchProductsAsync(ProductSearchBox.Text);
            StatusText.Text = "已按条件筛选商品。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnProductRefreshClick(object sender, RoutedEventArgs e)
        => await LoadAsync();

    private async void OnAddProductClick(object sender, RoutedEventArgs e)
    {
        var catalog = await _goodsService.GetCatalogAsync();
        var editor = new ProductEditorWindow(catalog.Brands, catalog.Categories, null,
            (brandId, productId) => _goodsService.GetPriceMatrixContextAsync(brandId, productId)) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.AddProductAsync(editor.Request), "商品已新增。");
    }

    private async void OnEditProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductView product)
        {
            StatusText.Text = "请先选择商品。";
            return;
        }

        var catalog = await _goodsService.GetCatalogAsync();
        var editor = new ProductEditorWindow(catalog.Brands, catalog.Categories, product,
            (brandId, productId) => _goodsService.GetPriceMatrixContextAsync(brandId, productId)) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.UpdateProductAsync(product.Id, editor.UpdateRequest), "商品已更新。");
    }

    private async void OnToggleProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductView product)
        {
            StatusText.Text = "请先选择商品。";
            return;
        }

        var status = product.Status == Product.StatusSale ? Product.StatusDisabled : Product.StatusSale;
        await RunAsync(() => _goodsService.SetProductStatusAsync(product.Id, status), $"商品状态已改为 {status}。");
    }

    private async void OnDeleteProductClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductView product)
        {
            StatusText.Text = "请先选择商品。";
            return;
        }

        if (System.Windows.MessageBox.Show(
                $"确认删除商品「{product.Name}」？此操作不可撤销。", "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await RunAsync(() => _goodsService.RemoveProductAsync(product.Id), "商品已删除。");
    }

    private async void OnComboClick(object sender, RoutedEventArgs e)
    {
        if (ProductsGrid.SelectedItem is not ProductView product)
        {
            StatusText.Text = "请先选择套餐商品。";
            return;
        }

        var editor = new ComboEditorWindow(_goodsService, product) { Owner = this };
        editor.ShowDialog();
        StatusText.Text = "套餐子品已维护。";
    }

    // ---------- 会员等级字典 ----------

    private async void OnAddLevelClick(object sender, RoutedEventArgs e)
    {
        var editor = new MemberLevelEditorWindow(null) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), "会员等级已保存。");
    }

    private async void OnEditLevelClick(object sender, RoutedEventArgs e)
    {
        if (LevelsGrid.SelectedItem is not MemberLevelView level)
        {
            StatusText.Text = "请先选择会员等级。";
            return;
        }

        var editor = new MemberLevelEditorWindow(level) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), "会员等级已更新。");
    }

    private async void OnToggleLevelClick(object sender, RoutedEventArgs e)
    {
        if (LevelsGrid.SelectedItem is not MemberLevelView level)
        {
            StatusText.Text = "请先选择会员等级。";
            return;
        }

        await RunAsync(() => _goodsService.SetMemberLevelEnabledAsync(level.Id, !level.Enabled),
            level.Enabled ? "会员等级已停用。" : "会员等级已启用。");
    }

    private async void OnDeleteLevelClick(object sender, RoutedEventArgs e)
    {
        if (LevelsGrid.SelectedItem is not MemberLevelView level)
        {
            StatusText.Text = "请先选择会员等级。";
            return;
        }

        if (System.Windows.MessageBox.Show(
                $"确认删除会员等级「{level.LevelCode}」？已被品牌开放或已有商品配置时将拒绝删除。", "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await RunAsync(() => _goodsService.RemoveMemberLevelAsync(level.Id), "会员等级已删除。");
    }

    // ---------- 品牌 ----------

    private async void OnAddBrandClick(object sender, RoutedEventArgs e)
    {
        var levels = await _goodsService.ListMemberLevelsAsync();
        var editor = new BrandEditorWindow(null, levels) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var brandId = await _goodsService.AddBrandAsync(editor.CreateRequest);
            await _goodsService.SetBrandPricingAsync(brandId, editor.PricingRequest);
        }, "品牌已新增。");
    }

    private async void OnEditBrandClick(object sender, RoutedEventArgs e)
    {
        if (BrandsGrid.SelectedItem is not ProductBrandView brand)
        {
            StatusText.Text = "请先选择品牌。";
            return;
        }

        var levels = await _goodsService.ListMemberLevelsAsync();
        var editor = new BrandEditorWindow(brand, levels) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _goodsService.UpdateBrandAsync(brand.Id, editor.UpdateRequest);
            await _goodsService.SetBrandPricingAsync(brand.Id, editor.PricingRequest);
        }, "品牌已更新。");
    }

    private async void OnDeleteBrandClick(object sender, RoutedEventArgs e)
    {
        if (BrandsGrid.SelectedItem is not ProductBrandView brand)
        {
            StatusText.Text = "请先选择品牌。";
            return;
        }

        await RunAsync(() => _goodsService.RemoveBrandAsync(brand.Id), "品牌已删除。");
    }

    // ---------- 分类 ----------

    private async void OnAddCategoryClick(object sender, RoutedEventArgs e)
    {
        var editor = new CategoryEditorWindow(null) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.AddCategoryAsync(editor.CreateRequest), "分类已新增。");
    }

    private async void OnEditCategoryClick(object sender, RoutedEventArgs e)
    {
        if (CategoriesGrid.SelectedItem is not ProductCategoryView category)
        {
            StatusText.Text = "请先选择分类。";
            return;
        }

        var editor = new CategoryEditorWindow(category) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        await RunAsync(() => _goodsService.UpdateCategoryAsync(category.Id, editor.UpdateRequest), "分类已更新。");
    }

    private async void OnDeleteCategoryClick(object sender, RoutedEventArgs e)
    {
        if (CategoriesGrid.SelectedItem is not ProductCategoryView category)
        {
            StatusText.Text = "请先选择分类。";
            return;
        }

        await RunAsync(() => _goodsService.RemoveCategoryAsync(category.Id), "分类已删除。");
    }
}
