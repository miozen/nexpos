using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Desktop.Admin.Pages;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>PosCheckoutWindow 分部实现：扫码枪拦截、条码/助记码联想与快捷搜索。</summary>
public partial class PosCheckoutWindow
{
    // ---------- 扫码 / 自动补全 ----------

    private void OnScanReceived(string barcode)
    {
        var match = _goodsList.FirstOrDefault(x =>
            string.Equals(x.Barcode, barcode, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            AddToCart(match);
            return;
        }

        ScanBox.Clear();
        _ = PromptQuickCreateProductAsync(barcode);
    }

    private static bool IsBarcodeLike(string keyword)
        => keyword.Length >= 6 && keyword.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private async Task PromptQuickCreateProductAsync(string barcode)
    {
        var clean = (barcode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(clean)) return;

        var canCreate = _currentUser.HasPermission(Domain.System.PermissionCatalog.GoodsEdit);
        if (!canCreate)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, $"条码「{clean}」尚未建档，请联系管理员新增商品。", autoHide: true);
            RestoreScanFocus();
            return;
        }

        _isModalOrAdminOpen = true;
        try
        {
            if (!NebulaConfirmDialog.Confirm(
                    this,
                    "未建档商品",
                    $"条码「{clean}」尚未录入系统，是否立即快速新建商品？",
                    confirmText: "立即建档"))
            {
                return;
            }

            var catalog = await _goodsService.GetCatalogAsync();
            var editor = new ProductEditorWindow(
                catalog.Brands,
                catalog.Categories,
                null,
                (brandId, productId) => _goodsService.GetPriceMatrixContextAsync(brandId, productId),
                initialBarcode: clean)
            {
                Owner = this
            };

            if (editor.ShowDialog() != true) return;

            var newProductId = await _goodsService.AddProductAsync(editor.Request);
            if (editor.HasStockChanged && _inventoryService is not null)
            {
                await _inventoryService.ManualAdjustAsync(
                    new ManualAdjustRequest(newProductId, editor.TargetStock, "前台快捷建档初始化库存"));
            }

            await RefreshGoodsAsync();
            var created = _goodsList.FirstOrDefault(x => x.Id == newProductId)
                          ?? _goodsList.FirstOrDefault(x => string.Equals(x.Barcode, clean, StringComparison.OrdinalIgnoreCase));
            if (created is not null)
            {
                AddToCart(created);
                FeedbackBar.Show(FeedbackLevel.Success, $"商品「{created.Name}」已建档并加入购物车。", autoHide: true);
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Success, "商品已建档。", autoHide: true);
            }
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message, autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"新建商品失败：{ex.Message}", autoHide: true);
        }
        finally
        {
            _isModalOrAdminOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnEnterEmpty()
    {
        // 旧版 useScanner：空缓冲回车 = 空格收款；输入框有内容时交给输入框自身处理。
        if (string.IsNullOrWhiteSpace(ScanBox.Text) && _cart.Count > 0 && !CheckoutButton.IsFocused)
        {
            OnCheckout(this, new RoutedEventArgs());
        }
    }

    private void OnScanTextChanged(object sender, TextChangedEventArgs e)
        => ScheduleSuggestions();

    private void ScheduleSuggestions()
    {
        _suggestionTimer.Stop();
        _suggestionTimer.Start();
    }

    private void OnSuggestionTimerTick(object? sender, EventArgs e)
    {
        _suggestionTimer.Stop();
        var keyword = ScanBox.Text.Trim();
        var generation = ++_suggestionGeneration;

        if (keyword.Length == 0)
        {
            _suggestions = [];
            SuggestionList.ItemsSource = _suggestions;
            ScanSuggestions.IsOpen = false;
            return;
        }

        var matches = _goodsList
            .Where(x => x.Barcode.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        x.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(x.MnemonicCode) && x.MnemonicCode.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            .Take(20)
            .ToList();
        if (generation != _suggestionGeneration)
        {
            return;
        }

        _suggestions = matches;
        SuggestionList.ItemsSource = _suggestions;
        SuggestionList.SelectedIndex = matches.Count > 0 ? 0 : -1;
        ScanSuggestions.IsOpen = matches.Count > 0;
    }

    private void OnScanKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ScanSuggestions.IsOpen = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && ScanSuggestions.IsOpen && _suggestions.Count > 0)
        {
            SuggestionList.SelectedIndex = Math.Min(SuggestionList.SelectedIndex + 1, _suggestions.Count - 1);
            if (SuggestionList.SelectedItem is not null) SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && ScanSuggestions.IsOpen && _suggestions.Count > 0)
        {
            SuggestionList.SelectedIndex = Math.Max(SuggestionList.SelectedIndex - 1, 0);
            if (SuggestionList.SelectedItem is not null) SuggestionList.ScrollIntoView(SuggestionList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (ScanSuggestions.IsOpen && SuggestionList.SelectedItem is GoodsListItem selected)
            {
                AddToCart(selected);
                ScanSuggestions.IsOpen = false;
                e.Handled = true;
                return;
            }

            var keyword = ScanBox.Text.Trim();
            if (keyword.Length == 0)
            {
                return;
            }

            var matches = _goodsList.Where(x =>
                string.Equals(x.Barcode, keyword, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, keyword, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.MnemonicCode) && x.MnemonicCode.Contains(keyword, StringComparison.OrdinalIgnoreCase))).ToList();
            if (matches.Count == 1)
            {
                AddToCart(matches[0]);
                ScanSuggestions.IsOpen = false;
            }
            else if (matches.Count > 1)
            {
                _suggestions = matches.Take(20).ToList();
                SuggestionList.ItemsSource = _suggestions;
                SuggestionList.SelectedIndex = 0;
                ScanSuggestions.IsOpen = true;
            }
            else if (IsBarcodeLike(keyword))
            {
                ScanBox.Clear();
                ScanSuggestions.IsOpen = false;
                _ = PromptQuickCreateProductAsync(keyword);
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Warning, $"未找到匹配商品：{keyword}", autoHide: true);
            }
            e.Handled = true;
            return;
        }

        if (!string.IsNullOrWhiteSpace(ScanBox.Text))
        {
            return;
        }

        if (e.Key == Key.Space)
        {
            var focused = Keyboard.FocusedElement;
            var isOtherInput = (focused is TextBox tb && !ReferenceEquals(tb, ScanBox))
                               || focused is PasswordBox
                               || focused is ComboBox;
            if (!PosShortcutPolicy.CanTriggerSpaceCheckout(
                    IsActive, _isModalOrAdminOpen, _isCheckoutInProgress,
                    ReferenceEquals(focused, ScanBox), isOtherInput, ScanBox.Text))
            {
                return;
            }

            if (_cart.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Info, "购物车为空，请先扫码或搜索商品。", autoHide: true);
            }
            else
            {
                OnCheckout(this, new RoutedEventArgs());
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            MoveActiveRow(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveActiveRow(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Add || e.Key == Key.OemPlus)
        {
            if (CartGrid.SelectedItem is CartRow row)
            {
                AdjustQuantity(row, 1m);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
        {
            if (CartGrid.SelectedItem is CartRow row)
            {
                AdjustQuantity(row, -1m);
            }
            e.Handled = true;
        }
    }

    private void OnSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is GoodsListItem item)
        {
            AddToCart(item);
            ScanSuggestions.IsOpen = false;
            RestoreScanFocus();
        }
    }

    private void OnSuggestionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is GoodsListItem item)
        {
            AddToCart(item);
            ScanSuggestions.IsOpen = false;
            RestoreScanFocus();
        }
    }

}