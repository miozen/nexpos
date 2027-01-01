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

/// <summary>PosCheckoutWindow 分部实现：收款结算弹窗、挂单/取单与开钱箱。</summary>
public partial class PosCheckoutWindow
{
    // ---------- 收款 ----------

    private async void OnCheckout(object sender, RoutedEventArgs e)
    {
        if (_isCheckoutInProgress)
        {
            return;
        }

        if (_cart.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "购物车为空，请先扫码添加商品。");
            RestoreScanFocus();
            return;
        }

        // 库存不足硬守卫（提示行内一键补货）
        var lowStockRow = _cart.FirstOrDefault(x => x.IsLowStock);
        if (lowStockRow is not null)
        {
            StockNoticeText.Text = $"结算中断！商品【{lowStockRow.GoodsName}】库存不足，当前仅剩 {lowStockRow.Stock:0.###} 件，请点击行内「补货」或调减数量。";
            StockNoticeBar.Visibility = Visibility.Visible;
            FeedbackBar.Show(FeedbackLevel.Warning, $"商品【{lowStockRow.GoodsName}】库存不足，请先补货。");
            RestoreScanFocus();
            return;
        }

        _isCheckoutInProgress = true;
        CheckoutButton.IsEnabled = false;
        try
        {
            if (Keyboard.FocusedElement is TextBox activeBox && activeBox.DataContext is CartRow activeRow)
            {
                if (decimal.TryParse(activeBox.Text.Trim(), out var parsedQty) && parsedQty >= 1m)
                {
                    activeRow.Quantity = Math.Min(9999m, Math.Floor(parsedQty));
                }
            }

            _trialTimer.Stop();
            var trial = await CalculateTrialAsync();
            if (trial is null)
            {
                return;
            }

            // 加载会员可用满减券与动态支付子标签字典
            IReadOnlyList<MemberAvailableCouponDto> availCoupons = [];
            if (_member is not null && _marketingService is not null)
            {
                try { availCoupons = await _marketingService.GetMemberAvailableCouponsAsync(_member.Id); } catch { }
            }

            IReadOnlyList<(string Code, string Name)> payTags = [];
            if (_dictService is not null)
            {
                try
                {
                    payTags = await _dictService.GetActiveOrderedAsync(SystemDictService.DictPaySubTag);
                }
                catch { }
            }

            IReadOnlyList<CheckoutTargetPlanOptionDto> targetPlans = [];
            if (_member is not null && _assetService is not null)
            {
                var cartBrandIds = trial.Lines
                    .Select(l => l.BrandId)
                    .Concat(_cart.Select(c => c.BrandId))
                    .Where(id => id.HasValue && id.Value > 0)
                    .Select(id => id!.Value)
                    .Distinct()
                    .ToList();
                if (cartBrandIds.Count > 0)
                {
                    try { targetPlans = await _assetService.ListCheckoutTargetPlanOptionsAsync(_member.Id, cartBrandIds); } catch { }
                }
            }

            var cartBrandLines = trial.Lines
                .Select(l => new CheckoutCartBrandLine(
                    l.BrandId ?? _cart.FirstOrDefault(c => c.GoodsId == l.GoodsId)?.BrandId,
                    l.SubTotal,
                    PosMath.RoundHalfUp(l.CouponAmount * l.Quantity)))
                .ToList();

            var ctx = new CheckoutDialogContext(
                BaseFinalPay: trial.FinalPayAmount,
                CouponDeduct: trial.ActualCouponDeduct,
                ParticipatingAmount: trial.ParticipatingAmount,
                TotalQuantity: _cart.Sum(x => x.Quantity),
                MemberId: _member?.Id ?? 0L,
                MemberName: _member?.Name,
                MemberPhone: _member?.Phone,
                MemberBalance: _member?.Balance ?? 0m,
                MemberCoupon: _member?.Coupon ?? 0m,
                MemberVoucherCount: _member?.VoucherCount ?? 0,
                AvailableCoupons: availCoupons,
                PaySubTags: payTags,
                TargetPlanOptions: targetPlans,
                CartBrandLines: cartBrandLines);

            // 打开混合收银工作站时，客显副屏进入「请支付」扫码态
            _displayState.PaymentPromptText = "请支付";
            _displayState.PaymentPromptAmount = trial.FinalPayAmount;

            _isModalOrAdminOpen = true;
            CheckoutDialogResult? dialogResult;
            try
            {
                var dialog = new CheckoutDialog(ctx) { Owner = this };
                if (dialog.ShowDialog() != true || dialog.Result is null)
                {
                    _displayState.PaymentPromptText = string.Empty;
                    return;
                }

                dialogResult = dialog.Result;
            }
            finally
            {
                _isModalOrAdminOpen = false;
            }

            await CheckoutAsync(dialogResult);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"收款过程发生异常：{ex.Message}");
        }
        finally
        {
            _isCheckoutInProgress = false;
            CheckoutButton.IsEnabled = true;
            RestoreScanFocus();
        }
    }

    private async Task CheckoutAsync(CheckoutDialogResult dialogResult)
    {
        try
        {
            var trialRequest = BuildTrialRequest() with
            {
                Payments = dialogResult.Payments,
                ManualDeduct = dialogResult.ManualDeduct,
                WaiveCoupon = dialogResult.WaiveCoupon,
                VoucherCount = dialogResult.VoucherCount,
                VoucherRule = dialogResult.VoucherRule
            };
            var requestNo = "REQ" + DateTime.Now.ToString("yyyyMMddHHmmss")
                + Random.Shared.Next(0, 10000).ToString("D4");
            var result = await _cashier.CheckoutAsync(new CheckoutRequest(
                requestNo, trialRequest, null, _member?.Name ?? "零售",
                SelectedTargetPlanIds: dialogResult.SelectedTargetPlanIds));

            _cart.Clear();
            // 结算成功后自动退出已绑定会员，左下角恢复显示「上一单结算快照」
            _member = null;
            UpdateMemberPanel();
            RefreshCart();
            ResetTotals();
            ResetDisplayOrderNo();

            LastTotalText.Text = $"¥{result.Pricing.FinalPayAmount:N2}";
            LastPaidText.Text = $"¥{result.Pricing.TotalPaid:N2}";
            LastCouponText.Text = $"¥{result.Pricing.ActualCouponDeduct:N2}";

            _displayState.ShowPaySuccess(result.Pricing.FinalPayAmount);
            var changeHint = result.Pricing.ChangeAmount > 0m ? $"，找零 ¥{result.Pricing.ChangeAmount:N2}" : string.Empty;
            FeedbackBar.Show(FeedbackLevel.Success, $"结算成功（{result.OrderNo}），实收 ¥{result.Pricing.FinalPayAmount:N2}{changeHint}。");

            if (!result.Replayed)
            {
                var hasCash = dialogResult.Payments.Any(p =>
                    string.Equals(p.PayMethodCode, PaymentMethod.Cash, StringComparison.OrdinalIgnoreCase));
                _ = _receiptPrint.PrintAfterCheckoutAsync(result.OrderNo, hasCash);
            }

            await RefreshGoodsAsync();
            _ = RestoreStandbyAfterDelayAsync();
            ScanBox.Focus();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"结算失败：{ex.Message}");
            ScanBox.Focus();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"结算发生系统异常：{ex.Message}");
            ScanBox.Focus();
        }
    }

    private CancellationTokenSource? _standbyCts;

    private async Task RestoreStandbyAfterDelayAsync()
    {
        _standbyCts?.Cancel();
        _standbyCts?.Dispose();
        var cts = new CancellationTokenSource();
        _standbyCts = cts;
        try
        {
            await Task.Delay(3000, cts.Token);
            // STAB-23: 仅当 3 秒内未开始下一笔新交易（购物车为空）时才恢复待机
            if (!cts.IsCancellationRequested && _cart.Count == 0)
            {
                _displayState.ShowStandby();
            }
        }
        catch (TaskCanceledException) { }
    }

    // ---------- 挂单 / 钱箱 ----------

    private void OnSuspend(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            if (_suspendedStore.LoadAll().Count == 0)
            {
                FeedbackBar.Show(FeedbackLevel.Info, "当前没有挂单记录。", autoHide: true);
            }
            else
            {
                OpenRetrieveDialog();
            }
            ScanBox.Focus();
            return;
        }

        try
        {
            _suspendedStore.Add(new SuspendedCartSnapshot
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                MemberId = _member?.Id ?? 0L,
                MemberName = _member?.Name ?? string.Empty,
                MemberPhone = _member?.Phone ?? string.Empty,
                MemberLevelDesc = _member?.LevelDesc ?? string.Empty,
                MemberBalance = _member?.Balance ?? 0m,
                MemberCoupon = _member?.Coupon ?? 0m,
                MemberVoucherCount = _member?.VoucherCount ?? 0,
                Total = _lastTrial?.FinalPayAmount ?? 0m,
                Cart = [.. _cart]
            });
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"挂单保存失败（请检查数据目录权限或磁盘空间）：{ex.Message}");
            ScanBox.Focus();
            return;
        }

        _cart.Clear();
        RefreshCart();
        ResetTotals();
        ResetDisplayOrderNo();
        UpdateSuspendCount();
        FeedbackBar.Show(NexPOS.Desktop.Controls.FeedbackLevel.Success, "订单已挂起，可随时点击「挂单」取回。", autoHide: true);
        ScanBox.Focus();
    }

    private void OpenRetrieveDialog()
    {
        var suspended = _suspendedStore.LoadAll();
        if (suspended.Count == 0)
        {
            FeedbackBar.Show(FeedbackLevel.Info, "没有挂单记录。", autoHide: true);
            return;
        }

        var dialog = new RetrieveSuspendedDialog(suspended) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedIndex < 0 ||
            dialog.SelectedIndex >= suspended.Count)
        {
            return;
        }

        // 按 Id 精确取回，避免持久化列表顺序变化导致取错单。
        var selected = suspended[dialog.SelectedIndex];
        SuspendedCartSnapshot? snapshot;
        try
        {
            snapshot = _suspendedStore.Take(selected.Id);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"取回挂单写盘失败：{ex.Message}");
            return;
        }
        if (snapshot is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该挂单已被取走，请重新选择。", autoHide: true);
            return;
        }

        _cart.Clear();
        foreach (var item in snapshot.Cart)
        {
            _cart.Add(item);
        }
        _member = snapshot.MemberId > 0
            ? new BoundMember(
                snapshot.MemberId, snapshot.MemberName, snapshot.MemberPhone,
                snapshot.MemberLevelDesc,
                string.IsNullOrWhiteSpace(snapshot.MemberLevelDesc) || snapshot.MemberLevelDesc is "普通会员" or "普通客"
                    ? []
                    : snapshot.MemberLevelDesc.Split(["  ", "、"], StringSplitOptions.RemoveEmptyEntries),
                snapshot.MemberBalance, snapshot.MemberCoupon,
                snapshot.MemberVoucherCount, [])
            : null;
        UpdateMemberPanel();
        RefreshCart();
        UpdateSuspendCount();
        ScheduleTrial();
    }

    private void UpdateSuspendCount()
    {
        var count = _suspendedStore.LoadAll().Count;
        SuspendCountText.Text = count > 0 ? count.ToString() : string.Empty;
    }

    private async void OnOpenDrawer(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var sent = await _receiptPrint.OpenCashDrawerAsync();
            FeedbackBar.Show(
                sent ? FeedbackLevel.Success : FeedbackLevel.Warning,
                sent ? "钱箱开启指令已发送。" : "未检测到默认打印机或发送失败，钱箱指令已跳过。",
                autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"开钱箱失败：{ex.Message}");
        }
        finally
        {
            if (sender is Button btn2) btn2.IsEnabled = true;
            ScanBox.Focus();
        }
    }

    private void ResetDisplayOrderNo()
    {
        _displayOrderNo = "POS" + DateTime.Now.ToString("yyyyMMddHHmmss")
            + Random.Shared.Next(0, 10000).ToString("D4");
        OrderNoText.Text = $"流水号: {_displayOrderNo}";
    }
}