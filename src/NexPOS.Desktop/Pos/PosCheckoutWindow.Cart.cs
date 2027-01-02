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

/// <summary>PosCheckoutWindow 分部实现：购物车增删改与实时库存回查。</summary>
public partial class PosCheckoutWindow
{
    // ---------- 购物车与库存 ----------

    private void RefreshCart()
    {
        for (var i = 0; i < _cart.Count; i++)
        {
            _cart[i].RowIndex = i + 1;
        }

        _stockNoticeDismissed = false;
        ShowStockNotice();
        // 仅在购物车清空时切回待机轮播，避免购物过程中修改数量导致客显闪烁跳回轮播
        if (_cart.Count == 0)
        {
            _displayState.ShowStandby();
        }
    }

    private void ShowStockNotice()
    {
        var insufficient = _cart.Where(x => x.Quantity > x.Stock).ToList();
        if (_stockNoticeDismissed || insufficient.Count == 0)
        {
            StockNoticeBar.Visibility = Visibility.Collapsed;
            return;
        }

        StockNoticeText.Text = string.Join("；", insufficient.Select(x =>
            x.Stock <= 0
                ? $"{x.GoodsName}：库存为 0，已选 {x.Quantity:N0}"
                : $"{x.GoodsName}：库存不足，现有 {x.Stock:N0}，已选 {x.Quantity:N0}"));
        StockNoticeBar.Visibility = Visibility.Visible;
    }

    private void AddToCart(GoodsListItem item)
    {
        var existing = _cart.FirstOrDefault(x => x.GoodsId == item.Id);
        CartRow targetRow;
        if (existing is not null)
        {
            existing.Quantity += 1m;
            targetRow = existing;
        }
        else
        {
            targetRow = new CartRow
            {
                GoodsId = item.Id,
                GoodsName = item.Name,
                Barcode = item.Barcode,
                BrandId = item.BrandId,
                CategoryId = item.CategoryId,
                CategoryName = item.CategoryName,
                Quantity = 1m,
                SalePrice = item.SalePrice,
                MemberPrice = item.SalePrice,
                CouponAmount = 0m,
                Stock = item.Stock,
                IsCombo = item.IsCombo,
                IsDiscountParticipable = item.IsDiscountParticipable
            };
            _cart.Add(targetRow);
        }

        var targetIndex = _cart.IndexOf(targetRow);
        _displayState.ActiveLineIndex = targetIndex;
        CartGrid.SelectedItem = targetRow;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_cart.Contains(targetRow))
            {
                CartGrid.ScrollIntoView(targetRow);
            }
        }), DispatcherPriority.Loaded);
        RefreshCart();
        ScheduleTrial();
        ScanBox.Clear();
        ScanBox.Focus();
    }

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not CartRow row)
        {
            return;
        }

        _cart.Remove(row);
        RefreshCart();
        ScheduleTrial();
        ScanBox.Focus();
    }

    private void OnQtyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row || !box.IsKeyboardFocusWithin)
        {
            return;
        }

        if (decimal.TryParse(box.Text.Trim(), out var parsed) && parsed >= 1m)
        {
            var clamped = Math.Min(9999m, Math.Floor(parsed));
            if (row.Quantity != clamped)
            {
                row.Quantity = clamped;
                ShowStockNotice();
                ScheduleTrial();
            }
        }
    }

    private void OnQtyLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row)
        {
            return;
        }

        if (!decimal.TryParse(box.Text.Trim(), out var qty) || qty < 1m)
        {
            qty = 1m;
        }

        qty = Math.Min(9999m, Math.Floor(qty));
        row.Quantity = qty;
        box.Text = qty.ToString("0");
        RefreshCart();
        ScheduleTrial();
    }

    private void OnQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CartRow row)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            ScanBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Add || e.Key == Key.OemPlus)
        {
            AdjustQuantity(row, 1m);
            e.Handled = true;
        }
        else if (e.Key == Key.Subtract || e.Key == Key.OemMinus)
        {
            AdjustQuantity(row, -1m);
            e.Handled = true;
        }
    }

    private void AdjustQuantity(CartRow row, decimal delta)
    {
        var next = Math.Clamp(row.Quantity + delta, 1m, 9999m);
        if (next == row.Quantity)
        {
            return;
        }

        row.Quantity = next;
        RefreshCart();
        ScheduleTrial();
    }

    private void MoveActiveRow(int delta)
    {
        if (_cart.Count == 0)
        {
            return;
        }

        var current = CartGrid.SelectedIndex;
        var next = current < 0
            ? (delta > 0 ? 0 : _cart.Count - 1)
            : Math.Clamp(current + delta, 0, _cart.Count - 1);
        CartGrid.SelectedIndex = next;
        CartGrid.ScrollIntoView(_cart[next]);
    }

    private void OnClearCart(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            return;
        }

        if (!NebulaConfirmDialog.Confirm(this, "清空购物车",
                "当前购物车非空，确定要彻底清空当前所有商品吗？",
                confirmText: "确认清空", isDanger: true))
        {
            ScanBox.Focus();
            return;
        }

        _cart.Clear();
        RefreshCart();
        ResetTotals();
        ResetDisplayOrderNo();
        ScanBox.Focus();
    }

}