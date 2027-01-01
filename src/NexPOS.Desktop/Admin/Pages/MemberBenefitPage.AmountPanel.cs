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

/// <summary>MemberBenefitPage 分部实现：品牌权益包（AMOUNT）购包、选包与多品补差提货面板。</summary>
public partial class MemberBenefitPage
{
    // ==================== P1-5: 品牌权益包（购买与补差均复用 CheckoutDialog，预览与确认合并为「预览提货」） ====================

    private async void OnAddAmountClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit) return;
        _isSubmitting = true;
        AddAmountButton.IsEnabled = false;
        try
        {
            List<BrandAmountPackageDto> pkgs;
            using (BeginScope())
            {
                pkgs = (await _assetService.ListAmountPackagesAsync()).Where(p => p.Enabled).ToList();
            }

            if (pkgs.Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "暂无启用的品牌权益包，请先在后台「品牌权益包配置」中添加。");
                return;
            }

            // 1. 选择权益包
            var picker = new AmountPackagePickerDialog(pkgs) { Owner = Window.GetWindow(this) };
            if (picker.ShowDialog() != true || picker.SelectedPackage is not { } pkg) return;

            // 2. 复用前台 POS 混合收银工作站（CheckoutDialog）完成组合支付
            var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
            var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
            var ctx = new CheckoutDialogContext(
                BaseFinalPay: pkg.SalePrice,
                CouponDeduct: 0m,
                ParticipatingAmount: 0m,
                TotalQuantity: 1m,
                MemberId: _selectedMember.Id,
                MemberName: _selectedMember.Name,
                MemberPhone: _selectedMember.Phone,
                MemberBalance: balance,
                MemberCoupon: coupon,
                MemberVoucherCount: _selectedMember.VoucherCount,
                AvailableCoupons: [],
                PaySubTags: _paySubTags,
                WindowTitle: "购买品牌权益包 · 混合收银工作站",
                TopNoticeText: $"品牌权益包：{pkg.BrandName} / {pkg.Name}（面额 ¥{pkg.FaceAmount:N2}，售价 ¥{pkg.SalePrice:N2}）",
                HideTargetPlanSection: true,
                ConfirmButtonText: "确认购买 [空格]",
                HideVoucherSection: true,
                HideManualDiscount: true);

            var checkoutDlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
            if (checkoutDlg.ShowDialog() != true || checkoutDlg.Result is null) return;

            var reqNo = $"AR{DateTime.Now:yyyyMMddHHmmss}{Random.Shared.Next(0, 10000):D4}";
            using (BeginScope())
            {
                await _assetService.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
                    _selectedMember.Id, pkg.BrandId, pkg.Id, pkg.Name,
                    pkg.FaceAmount, pkg.SalePrice, pkg.SalePrice,
                    reqNo, $"购买品牌权益包【{pkg.Name}】", null,
                    Payments: checkoutDlg.Result.Payments));
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"权益包购买成功（凭证号 {reqNo}）。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"购买权益包失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            AddAmountButton.IsEnabled = CanEdit;
        }
    }

    private void OnAmtUseRightChanged(object sender, SelectionChangedEventArgs e)
    {
        ResetAmountDraft();
        AmtGoodsSearchWrapper.Visibility = AmtUseRightCombo.SelectedItem is AmtUseRightOption ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetAmountDraft()
    {
        _amtDraftItems.Clear();
        AmtPickupDraftGrid.Visibility = Visibility.Collapsed;
        AmtActionRow.Visibility = Visibility.Collapsed;
    }

    private void OnAmtGoodsSearchChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(AmtGoodsSearchBox.Text);
        AmtGoodsPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        AmtGoodsClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        var kw = AmtGoodsSearchBox.Text.Trim();
        if (kw.Length == 0 || AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected)
        {
            AmtGoodsPopup.IsOpen = false;
            return;
        }

        var hits = _catalogGoods
            .Where(g => g.BrandId == selected.Right.BrandId && g.MatchesKeyword(kw))
            .Take(15)
            .ToList();
        AmtGoodsSuggestList.ItemsSource = hits;
        AmtGoodsSuggestList.SelectedIndex = hits.Count > 0 ? 0 : -1;
        AmtGoodsPopup.IsOpen = hits.Count > 0;
    }

    private void OnClearAmtGoodsSearchClick(object sender, RoutedEventArgs e)
    {
        AmtGoodsSearchBox.Clear();
        AmtGoodsPopup.IsOpen = false;
        AmtGoodsSearchBox.Focus();
    }

    private void OnAmtGoodsSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AmtGoodsPopup.IsOpen = false; e.Handled = true; return; }
        if (e.Key == Key.Down && AmtGoodsPopup.IsOpen)
        {
            AmtGoodsSuggestList.SelectedIndex = Math.Min(AmtGoodsSuggestList.SelectedIndex + 1, AmtGoodsSuggestList.Items.Count - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && AmtGoodsPopup.IsOpen)
        {
            AmtGoodsSuggestList.SelectedIndex = Math.Max(AmtGoodsSuggestList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var picked = AmtGoodsSuggestList.SelectedItem as GoodsOption ?? (AmtGoodsSuggestList.Items.Count > 0 ? AmtGoodsSuggestList.Items[0] as GoodsOption : null);
            if (picked is not null) AddAmountDraftGoods(picked);
            e.Handled = true;
        }
    }

    private void OnAmtGoodsSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if (AmtGoodsSuggestList.SelectedItem is GoodsOption g) AddAmountDraftGoods(g);
    }

    private void AddAmountDraftGoods(GoodsOption g)
    {
        if (AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected) return;
        if (selected.Right.BrandId > 0 && g.BrandId != selected.Right.BrandId)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该商品不属于所选权益包品牌。");
            return;
        }

        var existing = _amtDraftItems.FirstOrDefault(x => x.GoodsId == g.Id);
        if (existing is not null) existing.Quantity += 1m;
        else _amtDraftItems.Add(new AmtDraftItemRow(g));

        AmtGoodsPopup.IsOpen = false;
        AmtGoodsSearchBox.Clear();
        InvalidateAmountPreview();
    }

    private void OnAmtDraftMinus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row } && row.Quantity > 1m)
        {
            row.Quantity -= 1m;
            InvalidateAmountPreview();
        }
    }

    private void OnAmtDraftPlus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row })
        {
            row.Quantity += 1m;
            InvalidateAmountPreview();
        }
    }

    private void OnAmtDraftQtyLostFocus(object sender, RoutedEventArgs e) => CommitAmtDraftQtyInput(sender as TextBox);

    private void OnAmtDraftQtyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitAmtDraftQtyInput(sender as TextBox);
        e.Handled = true;
    }

    private void CommitAmtDraftQtyInput(TextBox? tb)
    {
        if (tb?.DataContext is not AmtDraftItemRow row) return;
        if (!int.TryParse(tb.Text.Trim(), out var qty) || qty < 1)
            qty = 1;
        var changed = row.Quantity != qty;
        row.Quantity = qty;
        BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateTarget();
        if (changed)
            InvalidateAmountPreview();
    }

    private void OnAmtDraftRemove(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AmtDraftItemRow row })
        {
            _amtDraftItems.Remove(row);
            InvalidateAmountPreview();
        }
    }

    private void InvalidateAmountPreview()
    {
        AmtPickupDraftGrid.Visibility = _amtDraftItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AmtActionRow.Visibility = _amtDraftItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewAmtPickupButton.IsEnabled = CanEdit && _amtDraftItems.Count > 0;
    }

    private async void OnPreviewAmtPickupClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting || _selectedMember is null || !CanEdit || AmtUseRightCombo.SelectedItem is not AmtUseRightOption selected || _amtDraftItems.Count == 0) return;

        _isSubmitting = true;
        PreviewAmtPickupButton.IsEnabled = false;
        try
        {
            var lines = _amtDraftItems.Select(x => new AmountPickupLineInput(x.GoodsId, x.Quantity)).ToList();
            AmountPickupPreviewDto prev;
            using (BeginScope())
            {
                prev = await _assetService.PreviewAmountPickupAsync(_selectedMember.Id, selected.Right.Id, lines);
            }

            // 1. 弹窗展示提货预览（商品明细 + 商品金额/权益抵扣/补差/余额后）
            var previewDlg = new AmountPickupPreviewWindow(prev) { Owner = Window.GetWindow(this) };
            if (previewDlg.ShowDialog() != true) return;

            // 2. 若需补差，复用前台 POS 混合收银工作站（CheckoutDialog）完成补差组合支付
            IReadOnlyList<PaymentRequest>? supplementPayments = null;
            if (prev.SupplementAmount > 0m)
            {
                var balance = _currentOverview?.MemberBalance ?? _selectedMember.Balance;
                var coupon = _currentOverview?.MemberCoupon ?? _selectedMember.Coupon;
                var ctx = new CheckoutDialogContext(
                    BaseFinalPay: prev.SupplementAmount,
                    CouponDeduct: 0m,
                    ParticipatingAmount: 0m,
                    TotalQuantity: _amtDraftItems.Sum(x => x.Quantity),
                    MemberId: _selectedMember.Id,
                    MemberName: _selectedMember.Name,
                    MemberPhone: _selectedMember.Phone,
                    MemberBalance: balance,
                    MemberCoupon: coupon,
                    MemberVoucherCount: _selectedMember.VoucherCount,
                    AvailableCoupons: [],
                    PaySubTags: _paySubTags,
                    WindowTitle: "权益提货补差 · 混合收银工作站",
                    TopNoticeText: $"商品总额 ¥{prev.GoodsAmount:N2}，权益抵扣 ¥{prev.RightDeductAmount:N2}，本次需补差 ¥{prev.SupplementAmount:N2}。",
                    HideTargetPlanSection: true,
                    ConfirmButtonText: "确认补差并提货 [空格]",
                    HideVoucherSection: true,
                    HideManualDiscount: true);

                var checkoutDlg = new CheckoutDialog(ctx) { Owner = Window.GetWindow(this) };
                if (checkoutDlg.ShowDialog() != true || checkoutDlg.Result is null) return;
                supplementPayments = checkoutDlg.Result.Payments;
            }

            // 3. 原子提交提货与出库
            BatchPickupAmountResult res;
            using (BeginScope())
            {
                res = await _assetService.BatchPickupAmountRightAsync(new BatchPickupAmountRequest(
                    _selectedMember.Id, selected.Right.Id, lines, supplementPayments, "品牌权益包提货"));
            }

            FeedbackBar.Show(FeedbackLevel.Success,
                res.SupplementAmount > 0m
                    ? $"提货成功（{res.PickupNo}）：权益抵扣 ¥{res.RightDeductAmount:N2}，补差 ¥{res.SupplementAmount:N2}。"
                    : $"提货成功（{res.PickupNo}）：权益抵扣 ¥{res.RightDeductAmount:N2}。");
            await LoadWorkspaceAsync();
        }
        catch (BusinessException ex) { FeedbackBar.Show(FeedbackLevel.Error, ex.Message); }
        catch (Exception ex) { FeedbackBar.Show(FeedbackLevel.Error, $"权益提货失败：{ex.Message}"); }
        finally
        {
            _isSubmitting = false;
            InvalidateAmountPreview();
        }
    }

}