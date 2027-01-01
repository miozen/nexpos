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

/// <summary>PosCheckoutWindow 分部实现：会员绑定切换与防抖自动计价试算。</summary>
public partial class PosCheckoutWindow
{
    // ---------- 会员 ----------

    private void OnBindMember(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new MemberPickerDialog(_memberService) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedMember is { } member)
            {
                var badges = member.BrandLevelDesc.Select(x => $"{x.Key} {x.Value}").ToList();
                _member = new BoundMember(
                    member.Id, member.Name, member.Phone,
                    badges.Count == 0 ? "普通会员" : string.Join("  ", badges),
                    badges,
                    member.Balance, member.Coupon, member.VoucherCount,
                    new Dictionary<string, string>(member.BrandLevels));
                // L-01: 切换会员前先重置各行为零售价与零券额，防止 UI 残留上一位会员价格
                foreach (var row in _cart)
                {
                    row.MemberPrice = row.SalePrice;
                    row.CouponAmount = 0m;
                }
                UpdateMemberPanel();
                ScheduleTrial();
            }
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "会员绑定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        ScanBox.Focus();
    }

    private void OnClearMember(object sender, RoutedEventArgs e)
    {
        _member = null;
        // 退出绑定会员后立即恢复购物车各行为零售价且清零会员券
        foreach (var row in _cart)
        {
            row.MemberPrice = row.SalePrice;
            row.CouponAmount = 0m;
        }
        UpdateMemberPanel();
        ScheduleTrial();
        ScanBox.Focus();
    }

    private void UpdateMemberPanel()
    {
        if (_member is null)
        {
            MemberPanel.Visibility = Visibility.Visible;
            MemberBoundPanel.Visibility = Visibility.Collapsed;
            return;
        }

        MemberPanel.Visibility = Visibility.Collapsed;
        MemberBoundPanel.Visibility = Visibility.Visible;
        BoundMemberNameText.Text = _member.Name;
        BoundMemberPhoneText.Text = _member.Phone;
        if (_member.LevelBadges.Count > 0)
        {
            BoundMemberLevelItems.ItemsSource = _member.LevelBadges;
            BoundMemberLevelItems.Visibility = Visibility.Visible;
            BoundMemberLevelEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            BoundMemberLevelItems.ItemsSource = null;
            BoundMemberLevelItems.Visibility = Visibility.Collapsed;
            BoundMemberLevelEmptyText.Visibility = Visibility.Visible;
        }
        BoundBalanceText.Text = $"¥{_member.Balance:N2}";
        BoundCouponText.Text = $"¥{_member.Coupon:N2}";
        BoundVoucherText.Text = $"{_member.VoucherCount} 张";
    }

    // ---------- 自动计价（旧版 runTrial，无独立按钮） ----------

    private void ScheduleTrial()
    {
        _trialTimer.Stop();
        _trialTimer.Start();
    }

    private void OnTrialTimerTick(object? sender, EventArgs e)
    {
        _trialTimer.Stop();
        _ = CalculateTrialAsync();
    }

    private TrialRequest BuildTrialRequest() => new(
        _cart.Select(x => new CartLineRequest(
            x.GoodsId, x.GoodsName, x.BrandId, x.Barcode, x.Quantity,
            x.MemberPrice, x.CouponAmount, x.IsDiscountParticipable, x.IsCombo,
            x.CategoryId, x.CategoryName)).ToList(),
        _member?.Id ?? 0L,
        0, null, 0m, false, []);

    private async Task<TrialResult?> CalculateTrialAsync()
    {
        if (_cart.Count == 0)
        {
            ResetTotals();
            return null;
        }

        var generation = ++_trialGeneration;
        try
        {
            var trial = await _cashier.TrialAsync(BuildTrialRequest());
            if (generation != _trialGeneration)
            {
                return null;
            }

            _lastTrial = trial;
            ApplyTrialToUi(trial);
            return trial;
        }
        catch (BusinessException ex)
        {
            if (generation != _trialGeneration)
            {
                return null;
            }
            _lastTrial = null;
            PromoText.Text = ex.Message;
            return null;
        }
    }

    private void ApplyTrialToUi(TrialResult trial)
    {
        // 将服务端按价格矩阵与品牌双轨重算的会员价/会员券写回每一行购物车
        var lineByGoods = trial.Lines.ToDictionary(x => x.GoodsId);
        foreach (var row in _cart)
        {
            if (lineByGoods.TryGetValue(row.GoodsId, out var priced))
            {
                row.MemberPrice = priced.MemberPrice;
                row.CouponAmount = priced.CouponAmount;
            }
        }

        TotalCountText.Text = $"共 {_cart.Sum(x => x.Quantity):0} 件";
        FinalPayText.Text = $"¥{trial.FinalPayAmount:N2}";
        PromoText.Text = trial.ParticipatingAmount > 0m
            ? $"满减总额: ¥{trial.ParticipatingAmount:N2}"
            : string.Empty;

        // 1:1 复刻原版 BottomConsole.vue：此处仅展示本单实际要抵扣的会员券总额（会员券属于会员资产）
        CouponText.Text = $"已省/券扣: ¥{trial.ActualCouponDeduct:N2}";

        // 实时推送结构化商品卡片与脱敏会员名至客显副屏状态机
        _displayState.MaskedMemberName = PosDisplayState.MaskMemberName(_member?.Name);
        _displayState.CartLines = trial.Lines.Select(x =>
            new DisplayCartLineItem(x.GoodsName, x.Quantity, x.RetailPrice, x.MemberPrice, x.SubTotal)).ToList();
        var mirror = string.Join("\n", trial.Lines.Select(x => $"{x.GoodsName} ×{x.Quantity:N0}  ¥{x.SubTotal:N2}"));
        _displayState.ShowCashier(mirror, string.Empty, string.Empty, trial.FinalPayAmount);
    }

    private void ResetTotals()
    {
        TotalCountText.Text = "共 0 件";
        FinalPayText.Text = "¥0.00";
        PromoText.Text = string.Empty;
        CouponText.Text = "已省/券扣: ¥0.00";
        _lastTrial = null;
        _displayState.CartLines = [];
        _displayState.MaskedMemberName = string.Empty;
    }

}