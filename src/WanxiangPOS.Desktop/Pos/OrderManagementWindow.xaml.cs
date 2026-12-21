using System.Windows;
using System.Windows.Input;
using WanxiangPOS.Application.Pos;
using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Desktop.Pos;

public partial class OrderManagementWindow : Window
{
    private readonly OrderQueryService _queryService;
    private readonly OrderRefundService _refundService;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private List<OrderHeaderView> _orders = [];

    public OrderManagementWindow(
        OrderQueryService queryService,
        OrderRefundService refundService,
        ReceiptPrintCoordinator receiptPrint)
    {
        InitializeComponent();
        _queryService = queryService;
        _refundService = refundService;
        _receiptPrint = receiptPrint;
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        try
        {
            _orders = _queryService.ListOrdersAsync().GetAwaiter().GetResult();
            OrderGrid.ItemsSource = _orders;
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "销售订单", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void OnOrderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OrderGrid.SelectedItem is OrderHeaderView order)
        {
            ShowDetail(order);
        }
    }

    private void ShowDetail(OrderHeaderView order)
    {
        try
        {
            var detail = _queryService.GetDetailAsync(order.OrderNo).GetAwaiter().GetResult();
            if (detail is null)
            {
                return;
            }

            var lines = string.Join("\n", detail.Lines.Select(x =>
                $"{x.GoodsName}  单价{x.GoodsPrice:N2} × {x.Quantity:N0}  已退{x.ReturnQuantity:N0}"));
            var pays = string.Join("\n", detail.Payments.Select(x =>
                $"{x.PayMethodName}{(string.IsNullOrWhiteSpace(x.PayTag) ? "" : $"({x.PayTag})")}  {x.OriginalAmount:N2}"));
            MessageBox.Show($"订单号：{detail.Header.OrderNo}\n状态：{detail.Header.Status}\n实付：¥{detail.Header.PayAmount:N2}\n\n明细：\n{lines}\n\n支付：\n{pays}",
                "订单详情", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "订单详情", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnFullRefund(object sender, RoutedEventArgs e)
    {
        if (OrderGrid.SelectedItem is not OrderHeaderView order)
        {
            MessageBox.Show("请先选择订单。", "整单退款", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show($"确定对订单 {order.OrderNo} 全额退款？", "整单退款", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var reason = PromptReason();
        _ = RefundAsync(new RefundRequest(order.OrderNo, "RET" + DateTime.Now.Ticks, true, null, reason));
    }

    private void OnPartialRefund(object sender, RoutedEventArgs e)
    {
        if (OrderGrid.SelectedItem is not OrderHeaderView order)
        {
            MessageBox.Show("请先选择订单。", "部分退款", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var detail = _queryService.GetDetailAsync(order.OrderNo).GetAwaiter().GetResult();
        if (detail is null)
        {
            return;
        }

        var returnable = detail.Lines.Where(x => x.ReturnQuantity < x.Quantity).ToList();
        if (returnable.Count == 0)
        {
            MessageBox.Show("该订单已无可退商品。", "部分退款", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new PartialRefundDialog(returnable);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        var reason = PromptReason();
        _ = RefundAsync(new RefundRequest(order.OrderNo, "PRET" + DateTime.Now.Ticks, false, dialog.Result, reason));
    }

    private string? PromptReason()
    {
        // D-027 #5：退款原因录入（新版新增字段）
        var dialog = new RefundReasonDialog { Owner = this };
        return dialog.ShowDialog() == true ? dialog.Reason : null;
    }

    private void OnReprint(object sender, RoutedEventArgs e)
    {
        if (OrderGrid.SelectedItem is not OrderHeaderView order)
        {
            MessageBox.Show("请先选择订单。", "重打小票", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 旧版约定：重打不开钱箱（P3 映射清单 #21）
        var sent = _receiptPrint.ReprintAsync(order.OrderNo).GetAwaiter().GetResult();
        MessageBox.Show(sent ? "小票已发送至默认打印机。" : "未发送小票（无打印机或打印失败），请检查打印配置。",
            "重打小票", MessageBoxButton.OK, sent ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void OnOpenDrawer(object sender, RoutedEventArgs e)
    {
        var opened = _receiptPrint.OpenCashDrawer();
        MessageBox.Show(opened ? "开钱箱指令已发送。" : "未发送开钱箱指令（无打印机或发送失败）。",
            "开钱箱", MessageBoxButton.OK, opened ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async Task RefundAsync(RefundRequest request)
    {
        try
        {
            var result = await _refundService.RefundAsync(request);
            MessageBox.Show($"退款成功！\n订单号：{result.OrderNo}\n退款金额：¥{result.RefundAmount:N2}\n状态：{result.Status}",
                "退款成功", MessageBoxButton.OK, MessageBoxImage.Information);
            Refresh();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(ex.Message, "退款失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
