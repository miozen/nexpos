using System.Windows;
using System.Windows.Media;
using NexPOS.Application.Pos;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// R3.5 星云风格销售订单详情弹窗（替代原始 MessageBox，展示订单概要、商品明细、支付构成及重打小票）。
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
        OrderNoText.Text = $"订单号：{h.OrderNo}";
        PayAmountText.Text = $"实付 ¥{h.PayAmount:N2}";

        var (label, bg, fg) = FormatOrderStatus(h.Status);
        StatusBadgeText.Text = label;
        StatusBadge.Background = bg;
        StatusBadgeText.Foreground = fg;

        var member = string.IsNullOrWhiteSpace(h.MemberName) ? "散客" : h.MemberName;
        var reasonPart = string.IsNullOrWhiteSpace(h.RefundReason) ? string.Empty : $"    退款原因：{h.RefundReason}";
        MetaText.Text = $"会员：{member}    应收：¥{h.FinalSalesAmount:N2}    支付时间：{h.PaymentTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}{reasonPart}";

        LinesGrid.ItemsSource = detail.Lines;
        PaymentsGrid.ItemsSource = detail.Payments;
    }

    public static (string Label, Brush Background, Brush Foreground) FormatOrderStatus(string? status)
    {
        var code = (status ?? string.Empty).Trim().ToUpperInvariant();
        return code switch
        {
            "PAID" or "SUCCESS" => ("已支付", CreateBrush("#ECFDF5"), CreateBrush("#059669")),
            "PARTIAL_REFUNDED" or "PARTIAL_RETURN" => ("部分退款", CreateBrush("#FFFBEB"), CreateBrush("#D97706")),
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

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
