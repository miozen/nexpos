using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

/// <summary>
/// 商品编辑弹窗（C-12 / C-13 / C-15 样板）。操作口径对齐旧版 GoodsPriceMatrix：
/// 品牌置顶必填，支持同行快捷新建品牌/分类，选定品牌后按其开放等级动态生成矩阵；
/// 绿叶（价+券双轨）模式下售价 = 会员价 + 券额，两端联动钳制；库存修改按 D-024 写 MANUAL 流水。
/// </summary>
public partial class ProductEditorWindow : Window
{
    private sealed record MatrixRow(string Code, TextBox PriceBox, TextBox? CouponBox);

    private readonly ProductView? _original;
    private readonly Func<long?, long?, Task<PriceMatrixContext>> _loadMatrix;
    private readonly Func<Window, Task<(IReadOnlyList<ProductBrandView> Brands, long? CreatedBrandId)>>? _quickAddBrand;
    private readonly Func<Window, Task<(IReadOnlyList<ProductCategoryView> Categories, long? CreatedCategoryId)>>? _quickAddCategory;
    private readonly List<MatrixRow> _matrixRows = new();

    private bool _initialized;
    private bool _couponEnabled;
    private object? _loadedBrandItem;
    private IReadOnlyList<LevelPriceInput>? _levelPrices;

    public ProductEditorWindow(
        IReadOnlyList<ProductBrandView> brands,
        IReadOnlyList<ProductCategoryView> categories,
        ProductView? original,
        Func<long?, long?, Task<PriceMatrixContext>> loadMatrix,
        Func<Window, Task<(IReadOnlyList<ProductBrandView> Brands, long? CreatedBrandId)>>? quickAddBrand = null,
        Func<Window, Task<(IReadOnlyList<ProductCategoryView> Categories, long? CreatedCategoryId)>>? quickAddCategory = null,
        string? initialBarcode = null)
    {
        InitializeComponent();
        _original = original;
        _loadMatrix = loadMatrix;
        _quickAddBrand = quickAddBrand;
        _quickAddCategory = quickAddCategory;

        QuickAddBrandButton.Visibility = _quickAddBrand is not null ? Visibility.Visible : Visibility.Collapsed;
        QuickAddCategoryButton.Visibility = _quickAddCategory is not null ? Visibility.Visible : Visibility.Collapsed;

        BindBrands(brands, original?.BrandId);
        BindCategories(categories, original?.CategoryId);

        if (original is null)
        {
            TitleText.Text = "新增商品";
            StockBox.Text = "0.00";
            if (!string.IsNullOrWhiteSpace(initialBarcode))
            {
                BarcodeBox.Text = initialBarcode.Trim();
            }
        }
        else
        {
            TitleText.Text = $"编辑商品：{original.Name}";
            BarcodeBox.Text = original.Barcode;
            NameBox.Text = original.Name;
            PurchasePriceBox.Text = FormatDecimal(original.PurchasePrice);
            SalePriceBox.Text = FormatDecimal(original.SalePrice);
            StockBox.Text = FormatDecimal(original.Stock);
            UnitBox.Text = original.Unit ?? string.Empty;
            SizeBox.Text = original.Size ?? string.Empty;
            DescriptionBox.Text = original.Description ?? string.Empty;
            IsComboCheck.IsChecked = original.IsCombo;
            if (original.IsCombo)
            {
                // DEF-004: 曾经是套餐永远是套餐，界面同步锁定防止降级
                IsComboCheck.IsEnabled = false;
            }
            IsDiscountCheck.IsChecked = original.IsDiscountParticipable;
        }

        UpdateStockInputState();
        Loaded += async (_, _) => await InitializeAsync();
    }

    public CreateProductRequest Request => new(
        SelectedBrandId, SelectedCategoryId, BarcodeBox.Text.Trim(), NameBox.Text.Trim(),
        ParseDecimal(PurchasePriceBox.Text), ParseDecimal(SalePriceBox.Text),
        NullIfEmpty(UnitBox.Text), NullIfEmpty(SizeBox.Text), NullIfEmpty(DescriptionBox.Text),
        IsDiscountCheck.IsChecked == true, IsComboCheck.IsChecked == true, _levelPrices);

    public UpdateProductRequest UpdateRequest => new(
        SelectedBrandId, SelectedCategoryId, BarcodeBox.Text.Trim(), NameBox.Text.Trim(),
        ParseDecimal(PurchasePriceBox.Text), ParseDecimal(SalePriceBox.Text),
        NullIfEmpty(UnitBox.Text), NullIfEmpty(SizeBox.Text), NullIfEmpty(DescriptionBox.Text),
        IsDiscountCheck.IsChecked == true, IsComboCheck.IsChecked == true,
        _original?.Status ?? "SALE", _levelPrices);

    /// <summary>用户录入的目标库存值。</summary>
    public decimal TargetStock => ParseDecimal(StockBox.Text);

    /// <summary>是否存在需要写入 MANUAL 库存流水的库存变更。</summary>
    public bool HasStockChanged => IsComboCheck.IsChecked != true
        && (_original is null ? TargetStock != 0m : TargetStock != _original.Stock);

    private long? SelectedBrandId => BrandCombo.SelectedItem is ProductBrandView b && b.Id > 0 ? b.Id : null;

    private long? SelectedCategoryId => CategoryCombo.SelectedItem is ProductCategoryView c && c.Id > 0 ? c.Id : null;

    private void BindBrands(IReadOnlyList<ProductBrandView> brands, long? selectedBrandId)
    {
        var items = new[] { new ProductBrandView(0, "（无品牌）", null, null, 0, false, string.Empty) }
            .Concat(brands).ToList();
        BrandCombo.ItemsSource = items;
        BrandCombo.SelectedItem = selectedBrandId.HasValue
            ? items.FirstOrDefault(x => x.Id == selectedBrandId.Value) ?? items[0]
            : items[0];
    }

    private void BindCategories(IReadOnlyList<ProductCategoryView> categories, long? selectedCategoryId)
    {
        var items = new[] { new ProductCategoryView(0, 0, "（无分类）", null, 0) }
            .Concat(categories).ToList();
        CategoryCombo.ItemsSource = items;
        CategoryCombo.SelectedItem = selectedCategoryId.HasValue
            ? items.FirstOrDefault(x => x.Id == selectedCategoryId.Value) ?? items[0]
            : items[0];
    }

    private async Task InitializeAsync()
    {
        _loadedBrandItem = BrandCombo.SelectedItem;
        await LoadMatrixAsync();
        _initialized = true;
    }

    private void OnIsComboChanged(object sender, RoutedEventArgs e) => UpdateStockInputState();

    private void UpdateStockInputState()
    {
        var isCombo = IsComboCheck.IsChecked == true;
        StockBox.IsReadOnly = isCombo;
        StockBox.ToolTip = isCombo
            ? "组合套餐库存由子品自动折算，不在此手工调整"
            : "修改库存将按 D-024 自动写入 MANUAL 库存流水";
    }

    private async void OnQuickAddBrandClick(object sender, RoutedEventArgs e)
    {
        if (_quickAddBrand is null) return;
        try
        {
            var (brands, createdId) = await _quickAddBrand(this);
            var targetId = createdId ?? SelectedBrandId;
            _initialized = false;
            BindBrands(brands, targetId);
            _loadedBrandItem = BrandCombo.SelectedItem;
            await LoadMatrixAsync();
            _initialized = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"新增品牌失败：{ex.Message}";
        }
    }

    private async void OnQuickAddCategoryClick(object sender, RoutedEventArgs e)
    {
        if (_quickAddCategory is null) return;
        try
        {
            var (categories, createdId) = await _quickAddCategory(this);
            BindCategories(categories, createdId ?? SelectedCategoryId);
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"新增分类失败：{ex.Message}";
        }
    }

    private async void OnBrandChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || ReferenceEquals(BrandCombo.SelectedItem, _loadedBrandItem))
        {
            return;
        }

        if (HasMatrixInput() && MessageBox.Show(
                "切换品牌会清空当前价格矩阵，是否继续？", "确认切换品牌",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            var previous = _loadedBrandItem;
            BrandCombo.SelectedItem = previous;
            return;
        }

        _loadedBrandItem = BrandCombo.SelectedItem;
        await LoadMatrixAsync();
    }

    private bool HasMatrixInput()
        => _matrixRows.Any(r =>
            !string.IsNullOrWhiteSpace(r.PriceBox.Text) && ParseDecimal(r.PriceBox.Text) != 0m ||
            r.CouponBox is not null && !string.IsNullOrWhiteSpace(r.CouponBox.Text) && ParseDecimal(r.CouponBox.Text) != 0m);

    private async Task LoadMatrixAsync()
    {
        SaveButton.IsEnabled = false;
        MatrixRows.Children.Clear();
        _matrixRows.Clear();
        _levelPrices = null;
        try
        {
            var context = await _loadMatrix(SelectedBrandId, _original?.Id);
            _couponEnabled = context.CouponEnabled;
            if (SelectedBrandId is null)
            {
                MatrixHint.Text = "请先选择品牌，再维护该品牌开放等级的会员价格。";
                return;
            }

            MatrixHint.Text = _couponEnabled
                ? "绿叶（价+券双轨）：售价 = 会员价 + 券额，修改会员价或券额时另一端自动换算。"
                : "当前品牌未启用价+券双轨，券额固定为 0，仅维护会员价。";

            foreach (var level in context.OpenLevels)
            {
                var existing = context.ExistingPrices.TryGetValue(level.LevelCode, out var price) ? price : null;
                _matrixRows.Add(BuildRow(level.LevelCode, level.DisplayName,
                    existing?.MemberPrice ?? 0m, existing?.MemberCoupon ?? 0m));
            }

            if (_matrixRows.Count == 0)
            {
                MatrixHint.Text = "当前品牌未开放会员等级，请先在品牌档案中配置开放等级。";
            }

            ErrorText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载价格矩阵失败：{ex.Message}";
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private MatrixRow BuildRow(string code, string displayName, decimal memberPrice, decimal memberCoupon)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });

        var label = new TextBlock
        {
            Text = $"{displayName}（{code}）",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black
        };
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var priceLabel = new TextBlock
        {
            Text = "会员价",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray
        };
        Grid.SetColumn(priceLabel, 1);
        row.Children.Add(priceLabel);

        var textBoxStyle = TryFindResource("AppTextBox") as Style;

        var priceBox = new TextBox
        {
            Style = textBoxStyle,
            Text = FormatDecimal(memberPrice)
        };
        AutomationProperties.SetAutomationId(priceBox, $"MemberPrice_{code}");
        Grid.SetColumn(priceBox, 2);
        row.Children.Add(priceBox);

        var couponLabel = new TextBlock
        {
            Text = "券额",
            FontSize = 12,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray,
            Visibility = _couponEnabled ? Visibility.Visible : Visibility.Collapsed
        };
        Grid.SetColumn(couponLabel, 3);
        row.Children.Add(couponLabel);

        var couponBox = new TextBox
        {
            Style = textBoxStyle,
            Text = FormatDecimal(_couponEnabled ? memberCoupon : 0m),
            Visibility = _couponEnabled ? Visibility.Visible : Visibility.Collapsed
        };
        AutomationProperties.SetAutomationId(couponBox, $"Coupon_{code}");
        Grid.SetColumn(couponBox, 4);
        row.Children.Add(couponBox);

        var result = new MatrixRow(code, priceBox, _couponEnabled ? couponBox : null);
        priceBox.LostFocus += (_, _) => OnMemberPriceLostFocus(result);
        couponBox.LostFocus += (_, _) =>
        {
            if (_couponEnabled)
            {
                OnCouponLostFocus(result);
            }
        };
        MatrixRows.Children.Add(row);
        return result;
    }

    /// <summary>绿叶双轨：修改会员价后，券额 = 售价 - 会员价；非双轨仅钳制会员价非负。</summary>
    private void OnMemberPriceLostFocus(MatrixRow row)
    {
        var price = ClampNonNegative(row.PriceBox.Text);
        var sale = SalePrice;
        if (_couponEnabled && row.CouponBox is not null)
        {
            price = Math.Min(price, sale);
            row.CouponBox.Text = FormatDecimal(sale - price);
        }

        row.PriceBox.Text = FormatDecimal(price);
    }

    /// <summary>绿叶双轨：修改券额后，会员价 = 售价 - 券额。</summary>
    private void OnCouponLostFocus(MatrixRow row)
    {
        if (row.CouponBox is null)
        {
            return;
        }

        var sale = SalePrice;
        var coupon = Math.Min(ClampNonNegative(row.CouponBox.Text), sale);
        row.CouponBox.Text = FormatDecimal(coupon);
        row.PriceBox.Text = FormatDecimal(sale - coupon);
    }

    private void OnSalePriceLostFocus(object sender, RoutedEventArgs e)
    {
        var sale = SalePrice;
        SalePriceBox.Text = FormatDecimal(sale);
        if (!_couponEnabled)
        {
            return;
        }

        foreach (var row in _matrixRows.Where(r => r.CouponBox is not null))
        {
            var coupon = Math.Min(ParseDecimal(row.CouponBox!.Text), sale);
            row.CouponBox.Text = FormatDecimal(coupon);
            row.PriceBox.Text = FormatDecimal(sale - coupon);
        }
    }

    private bool TryBuildLevelPrices(out List<LevelPriceInput> prices)
    {
        prices = new List<LevelPriceInput>();
        foreach (var row in _matrixRows)
        {
            if (!decimal.TryParse(row.PriceBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var price))
            {
                ErrorText.Text = $"等级 {row.Code} 的会员价不是有效数字。";
                return false;
            }

            var coupon = 0m;
            if (_couponEnabled && row.CouponBox is not null &&
                !decimal.TryParse(row.CouponBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out coupon))
            {
                ErrorText.Text = $"等级 {row.Code} 的券额不是有效数字。";
                return false;
            }

            prices.Add(new LevelPriceInput(row.Code, price, _couponEnabled ? coupon : 0m));
        }

        return true;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (SelectedBrandId is null)
        {
            ErrorText.Text = "品牌为必填项，请先选择品牌。";
            return;
        }

        if (string.IsNullOrWhiteSpace(BarcodeBox.Text) || string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ErrorText.Text = "条码和名称不能为空。";
            return;
        }

        if (IsComboCheck.IsChecked != true)
        {
            if (!decimal.TryParse(StockBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var stock) || stock < 0m)
            {
                ErrorText.Text = "库存必须为大于等于 0 的有效数字。";
                return;
            }
        }

        if (!TryBuildLevelPrices(out var prices))
        {
            return;
        }

        _levelPrices = prices;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private decimal SalePrice => Math.Max(0m, ParseDecimal(SalePriceBox.Text));

    private static decimal ClampNonNegative(string text)
    {
        var value = ParseDecimal(text);
        return value < 0m ? 0m : value;
    }

    private static decimal ParseDecimal(string text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) ? value : 0m;

    private static string FormatDecimal(decimal value) => value.ToString("0.00", CultureInfo.CurrentCulture);

    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
