using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Inventory;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 前台极速补货入库弹窗：支持行内一键补货（预填缺口数量）或顶部搜索任意商品入库，写入正式 RK- 入库单与库存流水。
/// </summary>
public partial class QuickRestockDialog : Window
{
    private sealed record GoodsOption(long Id, string Name, string Barcode, decimal Stock, decimal PurchasePrice)
    {
        public string Display => $"{Name}（{Barcode}）| 存 {Stock:0.###}";
    }

    private readonly InventoryManagementService _inventory;
    private long _selectedGoodsId;

    public QuickRestockDialog(
        InventoryManagementService inventory,
        long? fixedGoodsId = null,
        string? fixedGoodsName = null,
        string? fixedBarcode = null,
        decimal? fixedCurrentStock = null,
        int? suggestedQty = null)
    {
        InitializeComponent();
        _inventory = inventory;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        };

        if (fixedGoodsId is > 0)
        {
            _selectedGoodsId = fixedGoodsId.Value;
            GoodsPickPanel.Visibility = Visibility.Collapsed;
            SelectedGoodsNameText.Text = $"{fixedGoodsName}（{fixedBarcode}）";
            SelectedGoodsMetaText.Text = $"当前库存：{fixedCurrentStock ?? 0m:0.###}";
            QtyBox.Text = Math.Max(1, suggestedQty ?? 10).ToString();
            Loaded += async (_, _) =>
            {
                await LoadPurchasePriceAsync(fixedGoodsId.Value, fixedBarcode);
                QtyBox.Focus();
                QtyBox.SelectAll();
            };
        }
        else
        {
            Loaded += async (_, _) =>
            {
                await SearchGoodsAsync(string.Empty);
                GoodsSearchBox.Focus();
            };
        }
    }

    private async Task LoadPurchasePriceAsync(long goodsId, string? barcode)
    {
        try
        {
            var found = await _inventory.SearchGoodsAsync(barcode ?? string.Empty);
            var item = found.FirstOrDefault(x => x.Id == goodsId);
            if (item is not null)
            {
                CostBox.Text = item.PurchasePrice.ToString("0.00", CultureInfo.InvariantCulture);
                SelectedGoodsMetaText.Text = $"当前库存：{item.Stock:0.###}  |  参考进价：¥{item.PurchasePrice:N2}";
            }
        }
        catch { }
    }

    private async Task SearchGoodsAsync(string keyword)
    {
        try
        {
            var items = await _inventory.SearchGoodsAsync(keyword);
            var options = items.Take(50).Select(x => new GoodsOption(x.Id, x.Name, x.Barcode, x.Stock, x.PurchasePrice)).ToList();
            GoodsCombo.ItemsSource = options;
            if (options.Count > 0) GoodsCombo.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            ShowError($"查询商品失败：{ex.Message}");
        }
    }

    private void OnGoodsSelected(object sender, SelectionChangedEventArgs e)
    {
        if (GoodsCombo.SelectedItem is GoodsOption opt)
        {
            _selectedGoodsId = opt.Id;
            SelectedGoodsNameText.Text = $"{opt.Name}（{opt.Barcode}）";
            SelectedGoodsMetaText.Text = $"当前库存：{opt.Stock:0.###}  |  参考进价：¥{opt.PurchasePrice:N2}";
            CostBox.Text = opt.PurchasePrice.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    private bool _isSubmitting;

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting) return;
        if (_selectedGoodsId <= 0)
        {
            ShowError("请先选择要补货的商品。");
            return;
        }

        if (!int.TryParse(QtyBox.Text.Trim(), out var qty) || qty <= 0)
        {
            ShowError("补货数量必须为大于 0 的整数。");
            return;
        }

        if (!decimal.TryParse(CostBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cost) || cost < 0m)
        {
            ShowError("进货单价不能为负数。");
            return;
        }

        _isSubmitting = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            await _inventory.InboundAsync(new CreateInboundRequest(
                [new InventoryLineInput(_selectedGoodsId, qty, cost)],
                string.IsNullOrWhiteSpace(RemarkBox.Text) ? "前台极速补货" : RemarkBox.Text.Trim()));
            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            ShowError($"补货入库失败：{ex.Message}");
        }
        finally
        {
            _isSubmitting = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private void OnSearchGoodsClick(object sender, RoutedEventArgs e) => _ = SearchGoodsAsync(GoodsSearchBox.Text.Trim());
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) _ = SearchGoodsAsync(GoodsSearchBox.Text.Trim()); }
    private void OnBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e) { if (sender is TextBox tb) tb.SelectAll(); }
    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
