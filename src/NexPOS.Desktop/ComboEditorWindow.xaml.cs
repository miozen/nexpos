using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class ComboEditorWindow : Window
{
    private readonly GoodsManagementService _goodsService;
    private readonly ProductView _combo;

    public ComboEditorWindow(GoodsManagementService goodsService, ProductView combo)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _combo = combo;
        TitleText.Text = $"套餐：{combo.Name}（ID={combo.Id}）";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            ComboGrid.ItemsSource = await _goodsService.GetComboItemsAsync(_combo.Id);
            StatusText.Text = string.Empty;
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(SubGoodsIdBox.Text.Trim(), out var subId) ||
            !int.TryParse(QtyBox.Text.Trim(), out var qty))
        {
            StatusText.Text = "子品ID与数量必须为整数。";
            return;
        }

        try
        {
            await _goodsService.AddComboItemAsync(_combo.Id, subId, qty);
            await LoadAsync();
            StatusText.Text = "已添加子品。";
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (ComboGrid.SelectedItem is not ProductComboItemView item)
        {
            StatusText.Text = "请先选择子品。";
            return;
        }

        try
        {
            await _goodsService.RemoveComboItemAsync(item.Id);
            await LoadAsync();
            StatusText.Text = "已移除子品。";
        }
        catch (System.Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
