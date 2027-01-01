using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>MemberBenefitPage 分部实现：商品寄存（QUANTITY）办理、试算、结账与批量提货面板。</summary>
public partial class MemberBenefitPage
{
    // ==================== P1-4: 商品寄存（1:1 对齐 QuantityBenefitPanel.vue） ====================

    private void OnQtyGoodsSearchChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(QtyGoodsSearchBox.Text);
        QtyGoodsPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        QtyGoodsClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        var kw = QtyGoodsSearchBox.Text.Trim();
        if (kw.Length == 0)
        {
            QtyGoodsPopup.IsOpen = false;
            return;
        }

        var hits = _catalogGoods
            .Where(g => g.MatchesKeyword(kw))
            .Take(15)
            .ToList();
        QtyGoodsSuggestList.ItemsSource = hits;
        QtyGoodsSuggestList.SelectedIndex = hits.Count > 0 ? 0 : -1;
        QtyGoodsPopup.IsOpen = hits.Count > 0;
    }

    private void OnClearQtyGoodsSearchClick(object sender, RoutedEventArgs e)
    {
        QtyGoodsSearchBox.Clear();
        QtyGoodsPopup.IsOpen = false;
        QtyGoodsSearchBox.Focus();
    }

    private void OnQtyGoodsSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { QtyGoodsPopup.IsOpen = false; e.Handled = true; return; }
        if (e.Key == Key.Down && QtyGoodsPopup.IsOpen)
        {
            QtyGoodsSuggestList.SelectedIndex = Math.Min(QtyGoodsSuggestList.SelectedIndex + 1, QtyGoodsSuggestList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && QtyGoodsPopup.IsOpen)
        {
            QtyGoodsSuggestList.SelectedIndex = Math.Max(QtyGoodsSuggestList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var picked = QtyGoodsSuggestList.SelectedItem as GoodsOption ?? (QtyGoodsSuggestList.Items.Count > 0 ? QtyGoodsSuggestList.Items[0] as GoodsOption : null);
            if (picked is not null) AddDepositGoods(picked);
            e.Handled = true;
        }
    }

    private void OnQtyGoodsSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if (QtyGoodsSuggestList.SelectedItem is GoodsOption g) AddDepositGoods(g);
    }

    private void AddDepositGoods(GoodsOption g)
    {
        var existing = _depositItems.FirstOrDefault(x => x.GoodsId == g.Id);
        if (existing is not null) existing.Quantity += 1m;
        else _depositItems.Add(new DepositItemRow(g));

        QtyGoodsPopup.IsOpen = false;
        QtyGoodsSearchBox.Clear();
        QtyDepositCard.Visibility = Visibility.Visible;
        _ = RunDepositTrialAsync(0m);
    }

    private void OnDepositQtyMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row } && row.Quantity > 1m)
        {
            row.Quantity -= 1m;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private void OnDepositQtyPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row })
        {
            row.Quantity += 1m;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private void OnQtyInputGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    private void OnIntegerInputPreview(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(c => !char.IsDigit(c));
    }

    private void OnDecimalInputPreview(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox tb) return;
        foreach (var c in e.Text)
        {
            if (char.IsDigit(c)) continue;
            if (c == '.' && !tb.Text.Contains('.')) continue;
            e.Handled = true;
            return;
        }
    }

    private void OnDepositQtyLostFocus(object sender, RoutedEventArgs e) => CommitDepositQtyInput(sender as TextBox);

    private void OnDepositQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitDepositQtyInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitDepositQtyInput(TextBox? tb)
    {
        if (tb?.DataContext is not DepositItemRow row) return;
        if (!int.TryParse(tb.Text.Trim(), out var qty) || qty < 1)
            qty = 1;
        var changed = row.Quantity != qty;
        row.Quantity = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            _ = RunDepositTrialAsync(0m);
    }

    private void OnDepositRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DepositItemRow row })
        {
            _depositItems.Remove(row);
            QtyDepositCard.Visibility = _depositItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = RunDepositTrialAsync(0m);
        }
    }

    private async Task<TrialResult?> RunDepositTrialAsync(decimal manualDiscount)
    {
        if (_selectedMember is null || _depositItems.Count == 0 || _cashierService is null)
        {
            _depositTrial = null;
            QtyDepositSummaryText.Text = string.Empty;
            UpdateDepositButtonState();
            return null;
        }

        try
        {
            TrialResult trial;
            using (BeginScope())
            {
                trial = await _cashierService.TrialAsync(BuildDepositTrialRequest(manualDiscount, null));
            }

            _depositTrial = trial;
            var lineMap = trial.Lines.ToDictionary(x => x.GoodsId);
            foreach (var row in _depositItems)
            {
                if (lineMap.TryGetValue(row.GoodsId, out var l))
                {
                    row.RetailPrice = l.RetailPrice;
                    row.MemberPrice = l.MemberPrice;
                    row.MemberCoupon = PosMath.RoundHalfUp(l.CouponAmount * l.Quantity);
                    row.SubTotal = l.SubTotal;
                }
            }

            QtyDepositSummaryText.Text = $"已选 {_depositItems.Sum(x => x.Quantity):0} 件 · 应收 ¥{trial.FinalPayAmount:N2}";
            UpdateDepositButtonState();
            return trial;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"寄存试算失败：{ex.Message}");
            return null;
        }
    }

    private TrialRequest BuildDepositTrialRequest(decimal manualDiscount, IReadOnlyList<PaymentRequest>? payments) => new(
        _depositItems.Select(x => new CartLineRequest(
            x.GoodsId, x.Name, x.BrandId, x.Barcode, x.Quantity,
            x.MemberPrice, 0m, x.IsDiscountParticipable, x.IsCombo, x.CategoryId, x.CategoryName)).ToList(),
        _selectedMember?.Id,
        0, null, manualDiscount, false, payments);

    private void UpdateDepositButtonState()
    {
        AddQuantityButton.IsEnabled = CanEdit && _depositItems.Count > 0 && _depositTrial is not null && _cashierService is not null;
    }

    private void UpdatePreviewQtyPickupButtonState()
    {
        PreviewQtyPickupButton.IsEnabled = CanEdit && _qtyRightRows.Any(r => r.PickupQty > 0m);
    }

    private async void OnConfirmDepositClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || _depositTrial is null || _cashierService is null) return;

        // 复用前台 POS 混合收银工作站（CheckoutDialog），不另起第二套收银界面
        var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
        var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
        var ctx = new CheckoutDialogContext(
            BaseFinalPay: _depositTrial.FinalPayAmount,
            CouponDeduct: _depositTrial.ActualCouponDeduct,
            ParticipatingAmount: _depositTrial.ParticipatingAmount,
            TotalQuantity: _depositItems.Sum(x => x.Quantity),
            MemberId: _selectedMember.Id,
            MemberName: _selectedMember.Name,
            MemberPhone: _selectedMember.Phone,
            MemberBalance: balance,
            MemberCoupon: coupon,
            MemberVoucherCount: _selectedMember.VoucherCount,
            AvailableCoupons: [],
            PaySubTags: _paySubTags,
            TargetPlanOptions: [],
            CartBrandLines: [],
            WindowTitle: "商品寄存 · 混合收银工作站",
            TopNoticeText: "寄存确认收入并生成正式订单，但不会扣减实体库存。",
            HideTargetPlanSection: true,
            ConfirmButtonText: "确认寄存 [空格]");

        var dlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        _isSubmitting = true;
        AddQuantityButton.IsEnabled = false;
        try
        {
            var reqNo = $"QDP{DateTime.Now:yyyyMMddHHmmss}{Random.Shared.Next(0, 10000):D4}";
            var trialReq = BuildDepositTrialRequest(dlg.Result.ManualDeduct, dlg.Result.Payments) with
            {
                WaiveCoupon = dlg.Result.WaiveCoupon,
                VoucherCount = dlg.Result.VoucherCount,
                VoucherRule = dlg.Result.VoucherRule
            };
            CheckoutResult res;
            using (BeginScope())
            {
                res = await _cashierService.CheckoutDeferredQuantityAsync(new CheckoutRequest(
                    reqNo, trialReq, "商品寄存单", _selectedMember.Name));
            }

            _depositItems.Clear();
            _depositTrial = null;
            QtyDepositCard.Visibility = Visibility.Collapsed;
            QtyDepositSummaryText.Text = string.Empty;

            FeedbackBar.Show(FeedbackLevel.Success, $"商品已寄存（订单号 {res.OrderNo}，已确认收入、未扣减实体库存）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"办理寄存失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            UpdateDepositButtonState();
        }
    }

    private void OnRightPickupMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QtyRightRow row } && row.PickupQty > 0m)
        {
            row.PickupQty = Math.Max(0m, row.PickupQty - 1m);
            UpdatePreviewQtyPickupButtonState();
        }
    }

    private void OnRightPickupPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QtyRightRow row } && row.PickupQty < row.RemainingQty)
        {
            row.PickupQty = Math.Min(row.RemainingQty, row.PickupQty + 1m);
            UpdatePreviewQtyPickupButtonState();
        }
    }

    private void OnRightPickupLostFocus(object sender, RoutedEventArgs e) => CommitRightPickupInput(sender as TextBox);

    private void OnRightPickupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitRightPickupInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitRightPickupInput(TextBox? tb)
    {
        if (tb?.DataContext is not QtyRightRow row) return;
        if (!decimal.TryParse(tb.Text.Trim(), out var qty) || qty < 0m)
            qty = 0m;
        qty = Math.Clamp(PosMath.RoundHalfUp(qty), 0m, row.RemainingQty);
        var changed = row.PickupQty != qty;
        row.PickupQty = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            UpdatePreviewQtyPickupButtonState();
    }

    private async void OnPreviewQtyPickupClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null) return;
        var lines = _qtyRightRows
            .Where(r => r.PickupQty > 0m)
            .Select(r => new QuantityPickupLineInput(r.Source.Id, r.PickupQty))
            .ToList();
        if (lines.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请填写至少一项提货数量。");
            return;
        }

        _isSubmitting = true;
        PreviewQtyPickupButton.IsEnabled = false;
        try
        {
            QuantityPickupPreviewDto preview;
            using (BeginScope())
            {
                preview = await _assetService.PreviewQuantityPickupAsync(_selectedMember.Id, lines);
            }

            var dlg = new QuantityPickupPreviewWindow(preview) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;

            BatchPickupQuantityResult batchRes;
            using (BeginScope())
            {
                batchRes = await _assetService.BatchPickupQuantityRightsAsync(
                    new BatchPickupQuantityRequest(_selectedMember.Id, lines, "商品寄存提货"));
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"提货成功（提货单号 {batchRes.PickupNo}，共 {batchRes.Lines.Count} 项商品已出库）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"提货失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            UpdatePreviewQtyPickupButtonState();
        }
    }

}