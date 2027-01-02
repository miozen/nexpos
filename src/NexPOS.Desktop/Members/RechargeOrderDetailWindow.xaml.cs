using System.Windows;
using System.Windows.Media;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class RechargeOrderDetailWindow : Window
{
    private readonly MemberAssetBenefitService _assetService;
    private readonly CurrentUserSession _session;
    private readonly string _orderNo;

    public bool WasVoided { get; private set; }

    public RechargeOrderDetailWindow(MemberAssetBenefitService assetService, CurrentUserSession session, string orderNo)
    {
        InitializeComponent();
        _assetService = assetService;
        _session = session;
        _orderNo = orderNo;

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        ErrorText.Text = string.Empty;
        try
        {
            var dto = await _assetService.GetRechargeOrderAsync(_orderNo);
            OrderNoText.Text = $"单号：{dto.OrderNo}";
            MetaText.Text = $"创建时间：{dto.CreateTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            StatusText.Text = dto.StatusText;
            if (dto.Status == RechargeOrder.StatusVoid)
            {
                StatusBadge.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226));
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
            }

            TypeText.Text = dto.TypeText;
            MemberText.Text = $"{dto.MemberName}（{dto.MemberPhone}）";
            AmountText.Text = dto.Type == RechargeOrder.TypeVoucher ? $"{dto.Amount:0} 张" : $"¥{dto.Amount:0.00}";
            GiftText.Text = dto.GiftCoupon > 0m ? $"¥{dto.GiftCoupon:0.00}" : "无";
            RealAmountText.Text = $"¥{dto.RealAmount:0.00}";
            VoucherInfoText.Text = dto.Type == RechargeOrder.TypeVoucher
                ? $"共 {dto.VoucherIssuedCount} 张（未用 {dto.VoucherUnusedCount} / 已用 {dto.VoucherUsedCount}）"
                : "不适用";
            RemarkText.Text = string.IsNullOrWhiteSpace(dto.Remark) ? "无" : dto.Remark;

            VoidButton.IsEnabled = dto.CanVoid;
            VoidReasonBox.IsEnabled = dto.CanVoid;
            BlockHintText.Text = dto.CanVoid
                ? "确认红冲后将原路收回本单资产（满减券仅精准作废本单发放的未用券）。"
                : dto.VoidBlockReason ?? string.Empty;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            VoidButton.IsEnabled = false;
        }
    }

    private async void OnVoidClick(object sender, RoutedEventArgs e)
    {
        if (!NebulaConfirmDialog.Confirm(
            this,
            "红冲确认",
            $"确定对充值单【{_orderNo}】执行红冲吗？\n红冲后将原路收回本单增加的余额、赠券或本单发放的未用满减券。",
            "执行红冲",
            isDanger: true))
        {
            return;
        }

        ErrorText.Text = string.Empty;
        VoidButton.IsEnabled = false;
        try
        {
            using (_session.IsAdminSessionActive ? _session.BeginAdminScope() : null)
            {
                await _assetService.VoidRechargeAsync(_orderNo, VoidReasonBox.Text.Trim(), _session.AdminUser?.Username);
            }

            WasVoided = true;
            await LoadAsync();
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
            VoidButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"红冲失败：{ex.Message}";
            VoidButton.IsEnabled = true;
        }
    }
}
