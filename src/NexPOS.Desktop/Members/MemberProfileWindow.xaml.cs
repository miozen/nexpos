using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

public partial class MemberProfileWindow : Window
{
    private readonly MemberManagementService _service;
    private readonly long _memberId;
    private readonly OrderQueryService? _orderQueryService;
    private readonly MemberAssetBenefitService? _assetService;
    private readonly SystemDictService? _dictService;
    private readonly CurrentUserSession? _session;

    public MemberProfileWindow(
        MemberManagementService service,
        long memberId,
        OrderQueryService? orderQueryService = null,
        MemberAssetBenefitService? assetService = null,
        SystemDictService? dictService = null,
        CurrentUserSession? session = null)
    {
        InitializeComponent();
        _service = service;
        _memberId = memberId;
        _orderQueryService = orderQueryService ?? App.TryGetService<OrderQueryService>();
        _assetService = assetService ?? App.TryGetService<MemberAssetBenefitService>();
        _dictService = dictService ?? App.TryGetService<SystemDictService>();
        _session = session ?? App.TryGetService<CurrentUserSession>();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var member = await _service.GetDetailAsync(_memberId);
            if (member is null)
            {
                StatusText.Text = "会员不存在或已被删除。";
                return;
            }

            var remarkPart = string.IsNullOrWhiteSpace(member.Remark) ? string.Empty : $"    备注：{member.Remark}";
            DetailText.Text =
                $"会员：{member.Name}    手机：{member.Phone}\n" +
                $"余额：¥{member.Balance:N2}    会员券：¥{member.Coupon:N2}    满减券：{member.VoucherCount} 张\n" +
                $"累计消费：¥{member.ConsumeAmount:N2}    消费次数：{member.ConsumeTimes}    取消次数：{member.CancelTimes}\n" +
                $"品牌身份：{(member.BrandLevelDesc.Count == 0 ? "普通零售客" : string.Join("；", member.BrandLevelDesc.Select(x => $"{x.Key}: {x.Value}")))}\n" +
                $"最近到店：{(member.LastVisitTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "从未到店")}{remarkPart}";

            var consumeOrders = await _service.GetConsumeOrdersAsync(_memberId, take: 100);
            ConsumeOrdersGrid.ItemsSource = consumeOrders.Select(ConsumeOrderRow.From).ToList();

            var topGoods = await _service.GetTop20GoodsAsync(_memberId);
            TopGoodsGrid.ItemsSource = topGoods.Select(MemberGoodsRankRow.From).ToList();

            var logs = await _service.QueryLogsAsync(new MemberLogQuery(_memberId, null, null, null, Size: 50));
            LogsGrid.ItemsSource = logs.Items.Select(ProfileLogRow.From).ToList();
            StatusText.Text = $"消费记录 {consumeOrders.Count} 笔 · 资产流水 {logs.Total} 条（点击蓝色单号可直查关联单据）。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"画像加载失败：{ex.Message}";
        }
    }

    private async void OnConsumeOrderNoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ConsumeOrderRow row } || _orderQueryService is null)
        {
            return;
        }

        try
        {
            using var scope = _session?.IsAdminSessionActive == true ? _session.BeginAdminScope() : null;
            var detail = await _orderQueryService.GetDetailAsync(row.OrderNo);
            if (detail is not null)
            {
                new OrderDetailWindow(detail) { Owner = this }.ShowDialog();
            }
            else
            {
                StatusText.Text = $"未找到订单 {row.OrderNo}。";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"打开订单详情失败：{ex.Message}";
        }
    }

    private sealed record ConsumeOrderRow(
        string TimeText,
        string OrderNo,
        string StatusText,
        decimal TotalAmount,
        decimal PayAmount,
        decimal FinalSalesAmount,
        decimal ActualCouponDeduct,
        string Remark)
    {
        public static ConsumeOrderRow From(MemberConsumeOrderView view)
        {
            var (label, _, _) = OrderDetailWindow.FormatOrderStatus(view.Status);
            return new ConsumeOrderRow(
                view.PaymentTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                view.OrderNo,
                label,
                view.TotalAmount,
                view.PayAmount,
                view.FinalSalesAmount,
                view.ActualCouponDeduct,
                view.Remark ?? string.Empty);
        }
    }

    private async void OnOrderNoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProfileLogRow row } || !row.CanOpenDoc)
        {
            return;
        }

        var orderNo = row.OrderNo.Trim();
        try
        {
            using var scope = _session?.IsAdminSessionActive == true ? _session.BeginAdminScope() : null;

            if (orderNo.StartsWith("RC", StringComparison.OrdinalIgnoreCase))
            {
                if (_assetService is null || _session is null) return;
                new RechargeOrderDetailWindow(_assetService, _session, orderNo) { Owner = this }.ShowDialog();
                await LoadAsync();
                return;
            }

            if (orderNo.StartsWith("QP", StringComparison.OrdinalIgnoreCase))
            {
                if (_assetService is null) return;
                var dto = await _assetService.GetQuantityPickupReceiptAsync(orderNo);
                new BenefitPickupReceiptWindow(dto) { Owner = this }.ShowDialog();
                return;
            }

            if (orderNo.StartsWith("AP", StringComparison.OrdinalIgnoreCase))
            {
                if (_assetService is null) return;
                var dto = await _assetService.GetAmountPickupReceiptAsync(orderNo);
                new BenefitPickupReceiptWindow(dto) { Owner = this }.ShowDialog();
                return;
            }

            if (orderNo.StartsWith("AR", StringComparison.OrdinalIgnoreCase))
            {
                if (_assetService is null) return;
                var dto = await _assetService.GetBenefitReceiptDetailAsync("AMOUNT_RECEIPT", orderNo);
                new BenefitReceiptDetailWindow(dto) { Owner = this }.ShowDialog();
                return;
            }

            if (orderNo.StartsWith("MTR", StringComparison.OrdinalIgnoreCase))
            {
                if (_assetService is null) return;
                var dto = await _assetService.GetBenefitReceiptDetailAsync("TARGET_RECEIPT", orderNo);
                new BenefitReceiptDetailWindow(dto) { Owner = this }.ShowDialog();
                return;
            }

            if (_orderQueryService is null) return;
            var detail = await _orderQueryService.GetDetailAsync(orderNo);
            if (detail is null)
            {
                StatusText.Text = $"未找到关联单据：{orderNo}";
                return;
            }

            new OrderDetailWindow(detail) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"打开单据 {orderNo} 失败：{ex.Message}";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private sealed record ProfileLogRow(
        string TimeText,
        string TypeText,
        string OperateText,
        decimal Amount,
        decimal AfterAmount,
        string OrderNo,
        string Remark,
        bool CanOpenDoc)
    {
        public Visibility LinkVisibility => CanOpenDoc ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlainVisibility => CanOpenDoc ? Visibility.Collapsed : Visibility.Visible;
        public string PlainOrderNo => string.IsNullOrWhiteSpace(OrderNo) ? "—" : OrderNo;

        public static ProfileLogRow From(MemberLogView v)
        {
            var no = v.OrderNo?.Trim() ?? string.Empty;
            var canOpen = IsLinkableOrderNo(no);
            return new ProfileLogRow(
                TimeText: v.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                TypeText: TranslateType(v.Type),
                OperateText: TranslateOperate(v.OperateType),
                Amount: v.Amount,
                AfterAmount: v.AfterAmount,
                OrderNo: no,
                Remark: v.Remark ?? string.Empty,
                CanOpenDoc: canOpen);
        }

        private static bool IsLinkableOrderNo(string no)
        {
            if (string.IsNullOrWhiteSpace(no)) return false;
            return no.StartsWith("RC", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("REQ", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("QDP", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("QP", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("AP", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("AR", StringComparison.OrdinalIgnoreCase)
                   || no.StartsWith("MTR", StringComparison.OrdinalIgnoreCase)
                   || (no.Length >= 12 && char.IsDigit(no[0]));
        }

        private static string TranslateType(string? t) => (t ?? string.Empty).ToUpperInvariant() switch
        {
            "BALANCE" => "余额",
            "COUPON" => "会员券",
            "VOUCHER" => "满减券",
            _ => t ?? string.Empty
        };

        private static string TranslateOperate(string? op) => (op ?? string.Empty).ToUpperInvariant() switch
        {
            "RECHARGE" => "充值",
            "GIFT" => "充值赠送",
            "CONSUME" => "消费",
            "REFUND" => "退款",
            "VOID" => "红冲",
            "ADJUST" => "扣减",
            "ISSUE" => "发券",
            "IMPORT" => "导入",
            "MERGE" => "合并",
            _ => op ?? string.Empty
        };
    }
}
