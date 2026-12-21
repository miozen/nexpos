using System.Globalization;
using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class LevelPriceEditorWindow : Window
{
    private readonly GoodsManagementService _goodsService;
    private readonly ProductView _product;

    public LevelPriceEditorWindow(GoodsManagementService goodsService, ProductView product)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _product = product;
        TitleText.Text = $"等级价：{product.Name}（ID={product.Id}）";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            PricesGrid.ItemsSource = await _goodsService.GetLevelPricesAsync(_product.Id);
            StatusText.Text = string.Empty;
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private static decimal ParseDecimal(string text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) ? value : 0m;

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LevelCodeBox.Text))
        {
            StatusText.Text = "等级编码不能为空。";
            return;
        }

        try
        {
            await _goodsService.UpsertLevelPriceAsync(_product.Id, new UpsertLevelPriceRequest(
                LevelCodeBox.Text.Trim(), ParseDecimal(MemberPriceBox.Text), ParseDecimal(MemberCouponBox.Text)));
            await LoadAsync();
            StatusText.Text = "等级价已保存（券额是否生效由品牌用券策略决定）。";
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (PricesGrid.SelectedItem is not LevelPriceView price)
        {
            StatusText.Text = "请先选择等级价。";
            return;
        }

        try
        {
            await _goodsService.RemoveLevelPriceAsync(price.Id);
            await LoadAsync();
            StatusText.Text = "等级价已删除。";
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }
}
