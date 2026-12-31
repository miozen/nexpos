using System.Windows;
using System.Windows.Media;
using NexPOS.Application.Pos;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 全局统一销售订单详情弹窗（1:1 对齐原版 OrderDetailModal.vue 业务内容，采用 NexPOS 星云蓝紫风格）：
/// 展示会员多品牌身份、资金瀑布流（强一致性核算）、商品物理快照、支付构成明细及防篡改操作审计日志。
/// </summary>
public partial class OrderDetailWindow : Window
{
    private readonly OrderDetailView _detail;
    private readonly Func<string, Task<bool>>? _onReprint;

    public OrderDetailWindow(OrderDetailView detail, Func<string, Task<bool>>? onReprint = null)
    {
        InitializeComponent();
        _detail = detail;
        _onReprint = onReprint;
        ReprintButton.Visibility = onReprint is not null ? Visibility.Visible : Visibility.Collapsed;

        var h = detail.Header;
        Title = $"订单详情 - {h.OrderNo}";
        OrderNoText.Text = $"订单号：{h.OrderNo}";
        OperatorText.Text = $"操作员：{(string.IsNullOrWhiteSpace(h.OperatorName) ? "—" : h.OperatorName)}";
        PaymentTimeText.Text = $"交易时间：{h.PaymentTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}";

        var (label, bg, fg) = FormatOrderStatus(h.Status);
        StatusBadgeText.Text = label;
        StatusBadge.Background = bg;
        StatusBadgeText.Foreground = fg;

        // 1. 会员信息
        MemberNameText.Text = string.IsNullOrWhiteSpace(h.MemberName) ? "散客" : h.MemberName;
        MemberPhoneText.Text = string.IsNullOrWhiteSpace(h.MemberPhone) ? "—" : h.MemberPhone;
        var brandLevels = detail.MemberBrandLevels ?? [];
        if (brandLevels.Count > 0)
        {
            MemberBrandLevelsList.ItemsSource = brandLevels;
            MemberBrandLevelsList.Visibility = Visibility.Visible;
            NoMemberIdentityText.Visibility = Visibility.Collapsed;
        }
        else
        {
            MemberBrandLevelsList.Visibility = Visibility.Collapsed;
            NoMemberIdentityText.Visibility = Visibility.Visible;
        }

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(h.Remark)) notes.Add($"订单备注：{h.Remark}");
        if (!string.IsNullOrWhiteSpace(h.RefundReason)) notes.Add($"退款原因：{h.RefundReason}");
        if (notes.Count > 0)
        {
            NoteText.Text = string.Join("    |    ", notes);
            NoteSection.Visibility = Visibility.Visible;
        }

        // 2. 资金瀑布流（强一致性核算）
        TotalAmountText.Text = $"¥{h.TotalAmount:N2}";
        PayAmountText.Text = $"¥{h.PayAmount:N2}";
        BalanceAmountText.Text = $"¥{h.BalanceAmount:N2}";
        ScanAmountText.Text = $"¥{h.ScanAmount:N2}";
        ScanTagsList.ItemsSource = detail.ScanTagLabels ?? [];
        CashAmountText.Text = $"¥{h.CashAmount:N2}";
        CostAmountText.Text = $"¥{h.CostAmount:N2}";
        ActualCouponText.Text = $"- ¥{h.ActualCouponDeduct:N2}";
        WaivedCouponText.Text = $"- ¥{h.WaivedCouponAmount:N2}";
        VoucherDeductText.Text = $"- ¥{h.UseVoucherAmount:N2}";
        ManualDiscountText.Text = $"- ¥{h.ManualDiscountAmount:N2}";

        if (h.RefundAmount > 0m)
        {
            RefundRowDef.Height = new GridLength(36);
            RefundCell0.Visibility = Visibility.Visible;
            RefundCell1.Visibility = Visibility.Visible;
            RefundCell2.Visibility = Visibility.Visible;
            RefundCell3.Visibility = Visibility.Visible;
            RefundAmountText.Text = $"- ¥{h.RefundAmount:N2}";
            NetSalesAmountText.Text = $"¥{h.FinalSalesAmount:N2}";
            NetIncomeBadgeText.Text = $"当前净收：¥{h.FinalSalesAmount:N2}";
            NetIncomeBadgeText.Visibility = Visibility.Visible;
        }

        // 3. 商品物理快照
        var dangerBrush = CreateBrush("#DC2626");
        var mutedBrush = CreateBrush("#94A3B8");
        LinesGrid.ItemsSource = detail.Lines.Select(x => new LineDisplayRow(
            x.GoodsName,
            string.IsNullOrWhiteSpace(x.Barcode) ? "—" : x.Barcode,
            x.SalePrice,
            x.GoodsPrice,
            x.Quantity,
            x.ReturnQuantity,
            x.PurchasePrice,
            x.Coupon,
            x.ReturnQuantity > 0m ? dangerBrush : mutedBrush,
            x.ReturnQuantity > 0m ? FontWeights.Bold : FontWeights.Normal)).ToList();

        // 4. 支付构成明细
        PaymentsGrid.ItemsSource = detail.Payments.Select(x => new PaymentDisplayRow(
            x.PayMethodName,
            string.IsNullOrWhiteSpace(x.PayTagLabel) ? (string.IsNullOrWhiteSpace(x.PayTag) ? "—" : x.PayTag) : x.PayTagLabel,
            x.OriginalAmount,
            x.NetAmount,
            x.ChangeAllocated)).ToList();

        // 5. 防篡改操作审计日志
        var logs = detail.Logs ?? [];
        if (logs.Count > 0)
        {
            AuditLogsList.ItemsSource = logs.Select(x => new AuditLogDisplayRow(
                x.FormattedDescription,
                $"{x.CreateTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}    操作人：{(string.IsNullOrWhiteSpace(x.CreateBy) ? "系统" : x.CreateBy)}")).ToList();
            AuditLogsList.Visibility = Visibility.Visible;
            EmptyLogsText.Visibility = Visibility.Collapsed;
        }
        else
        {
            AuditLogsList.Visibility = Visibility.Collapsed;
            EmptyLogsText.Visibility = Visibility.Visible;
        }
    }

    public static (string Label, Brush Background, Brush Foreground) FormatOrderStatus(string? status)
    {
        var code = (status ?? string.Empty).Trim().ToUpperInvariant();
        return code switch
        {
            "PAID" or "SUCCESS" or "DONE" => ("已支付", CreateBrush("#ECFDF5"), CreateBrush("#059669")),
            "PARTIAL" or "PARTIAL_REFUNDED" or "PARTIAL_RETURN" => ("部分退款", CreateBrush("#FFFBEB"), CreateBrush("#D97706")),
            "REFUNDED" or "RETURN" => ("已退款", CreateBrush("#FEF2F2"), CreateBrush("#DC2626")),
            "CANCELLED" or "CLOSED" => ("已取消", CreateBrush("#F1F5F9"), CreateBrush("#64748B")),
            _ => (string.IsNullOrWhiteSpace(status) ? "未知" : status!, CreateBrush("#F1F5F9"), CreateBrush("#64748B"))
        };
    }

    private async void OnReprintClick(object sender, RoutedEventArgs e)
    {
        if (_onReprint is null) return;
        ReprintButton.IsEnabled = false;
        try
        {
            var ok = await _onReprint(_detail.Header.OrderNo);
            HintText.Text = ok ? "小票已发送至默认打印机（未开钱箱）。" : "未发送小票（未配置打印机或打印失败）。";
        }
        finally
        {
            ReprintButton.IsEnabled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>将嵌套 DataGrid 捕获的鼠标滚轮事件转发给外层 ScrollViewer，消除滚动卡顿。</summary>
    private void OnNestedGridPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        MainScrollViewer.ScrollToVerticalOffset(MainScrollViewer.VerticalOffset - e.Delta * 0.6);
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private sealed record LineDisplayRow(
        string GoodsName,
        string Barcode,
        decimal SalePrice,
        decimal GoodsPrice,
        decimal Quantity,
        decimal ReturnQuantity,
        decimal PurchasePrice,
        decimal Coupon,
        Brush ReturnQuantityBrush,
        FontWeight ReturnQuantityWeight);

    private sealed record PaymentDisplayRow(
        string PayMethodName,
        string PayTagDisplay,
        decimal OriginalAmount,
        decimal NetAmount,
        decimal ChangeAllocated);

    private sealed record AuditLogDisplayRow(
        string FormattedDescription,
        string MetaText);
}
