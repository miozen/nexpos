using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class MemberRechargeWindow : Window
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly CurrentUserSession _session;
    private readonly long _memberId;
    private readonly bool _useCashierSession;
    private bool _ready;

    public MemberRechargeResult? Result { get; private set; }

    public MemberRechargeWindow(
        MemberAssetBenefitService assetService,
        CurrentUserSession session,
        long memberId,
        string memberName,
        string memberPhone,
        decimal balance,
        decimal coupon,
        int voucherCount,
        bool useCashierSession = false)
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; } };
        _assetService = assetService;
        _session = session;
        _memberId = memberId;
        _useCashierSession = useCashierSession;

        MemberTitleText.Text = memberName;
        MemberSubText.Text = string.IsNullOrWhiteSpace(memberPhone) ? "无手机号" : memberPhone;
        BalanceBadgeText.Text = $"余额 ¥{balance:0.00}";
        CouponBadgeText.Text = $"会员券 ¥{coupon:0.00}";
        VoucherBadgeText.Text = $"满减券 {voucherCount} 张";

        _ready = true;
        Loaded += async (_, _) => await LoadCouponRulesAsync();
    }

    private async Task LoadCouponRulesAsync()
    {
        try
        {
            var rules = await _assetService.ListCouponRulesAsync(onlyEnabled: true);
            VoucherRuleCombo.ItemsSource = rules;
            if (rules.Count > 0)
            {
                VoucherRuleCombo.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载满减券规则失败：{ex.Message}";
        }
    }

    private void OnBalAmountChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        if (decimal.TryParse(BalAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
        {
            var isNeg = val < 0m;
            BalRealAmountBox.IsEnabled = !isNeg;
            BalGiftCouponBox.IsEnabled = !isNeg;
            if (isNeg)
            {
                BalRealAmountBox.Text = "0.00";
                BalGiftCouponBox.Text = "0.00";
                BalHintText.Text = "当前为【负数扣减模式】：将从余额中安全扣减并保存审计流水（不产生实收与赠券）。";
            }
            else
            {
                BalRealAmountBox.Text = val.ToString("0.00", CultureInfo.InvariantCulture);
                BalHintText.Text = "提示：正数为充值，输入负数（如 -50）可执行安全扣减并记录审计流水，扣减后余额不得低于 0。";
            }
        }
    }

    private void OnCpnAmountChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        if (decimal.TryParse(CpnAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
        {
            var isNeg = val < 0m;
            CpnRealAmountBox.IsEnabled = !isNeg;
            if (isNeg)
            {
                CpnRealAmountBox.Text = "0.00";
                CpnHintText.Text = "当前为【负数扣减模式】：将从会员券中安全扣减并保存审计流水。";
            }
            else
            {
                CpnRealAmountBox.Text = val.ToString("0.00", CultureInfo.InvariantCulture);
                CpnHintText.Text = "提示：正数为直充购券，输入负数（如 -20）可直接扣减会员券并保存流水。";
            }
        }
    }

    private void OnVoucherQtyChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        if (int.TryParse(VoucherQtyBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty))
        {
            var isNeg = qty < 0;
            VoucherRealAmountBox.IsEnabled = !isNeg;
            if (isNeg)
            {
                VoucherRealAmountBox.Text = "0.00";
                VoucherHintText.Text = $"当前为【负数扣减模式】：将作废该规则下 {Math.Abs(qty)} 张未使用满减券并记录流水。";
            }
            else
            {
                VoucherHintText.Text = "提示：正数为按规则发券（写入来源单号支持精准红冲），输入负数（如 -1）可安全扣减该规则下的未使用满减券。";
            }
        }
    }

    private async void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        SubmitButton.IsEnabled = false;
        try
        {
            MemberRechargeRequest req;
            var useAdmin = !_useCashierSession && _session.IsAdminSessionActive;
            var op = useAdmin
                ? (_session.AdminUser?.Username ?? _session.Current?.Username ?? "admin")
                : (_session.Current?.Username ?? _session.AdminUser?.Username ?? "admin");
            switch (RechargeTabControl.SelectedIndex)
            {
                case 0:
                    if (!decimal.TryParse(CpnAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cpnAmt) || cpnAmt == 0m)
                    {
                        ErrorText.Text = "请输入有效的非零会员券变动额。";
                        return;
                    }

                    decimal.TryParse(CpnRealAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cpnReal);
                    req = new MemberRechargeRequest(
                        _memberId, RechargeOrder.TypeCoupon, cpnAmt,
                        RealAmount: cpnAmt > 0m ? cpnReal : 0m,
                        Remark: CpnRemarkBox.Text.Trim(),
                        OperatorName: op);
                    break;

                case 1:
                    if (!decimal.TryParse(BalAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var balAmt) || balAmt == 0m)
                    {
                        ErrorText.Text = "请输入有效的非零余额变动金额。";
                        return;
                    }

                    decimal.TryParse(BalRealAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var balReal);
                    decimal.TryParse(BalGiftCouponBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var balGift);
                    req = new MemberRechargeRequest(
                        _memberId, RechargeOrder.TypeBalance, balAmt,
                        GiftCoupon: balAmt > 0m ? balGift : 0m,
                        RealAmount: balAmt > 0m ? balReal : 0m,
                        Remark: BalRemarkBox.Text.Trim(),
                        OperatorName: op);
                    break;

                default:
                    if (VoucherRuleCombo.SelectedItem is not CouponRuleDto rule)
                    {
                        ErrorText.Text = "请先选择满减券规则。";
                        return;
                    }

                    if (!int.TryParse(VoucherQtyBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) || qty == 0)
                    {
                        ErrorText.Text = "请输入有效的非零满减券变动张数。";
                        return;
                    }

                    decimal.TryParse(VoucherRealAmountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var vReal);
                    req = new MemberRechargeRequest(
                        _memberId, RechargeOrder.TypeVoucher, 0m,
                        RealAmount: qty > 0 ? vReal : 0m,
                        RuleId: rule.Id,
                        Quantity: qty,
                        Remark: VoucherRemarkBox.Text.Trim(),
                        OperatorName: op);
                    break;
            }

            using (useAdmin ? _session.BeginAdminScope() : null)
            {
                Result = await _assetService.RechargeAsync(req);
            }

            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"办理失败：{ex.Message}";
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }
}
