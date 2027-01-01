using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 1:1 复刻原版「销售单查询与审计中心」（今天/近3天/近7天/近1个月、左单据流、右8项核算等式/资金组成/单品退货/补打小票/整单退款）。
/// </summary>
public partial class PosSalesOrderWindow : Window
{
    private readonly OrderQueryService _orderQuery;
    private readonly OrderRefundService _orderRefund;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly MemberManagementService? _memberService;
    private readonly SystemDictService? _dictService;
    private Dictionary<string, string> _paySubTagMap = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _payMethodMap = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<long, List<string>> _memberLevelCache = [];
    private List<OrderHeaderView> _allOrders = [];
    private OrderDetailView? _currentDetail;
    private int _rangeDays = 1;

    public PosSalesOrderWindow(
        OrderQueryService orderQuery,
        OrderRefundService orderRefund,
        ReceiptPrintCoordinator receiptPrint,
        MemberManagementService? memberService = null,
        SystemDictService? dictService = null)
    {
        InitializeComponent();
        _orderQuery = orderQuery;
        _orderRefund = orderRefund;
        _receiptPrint = receiptPrint;
        _memberService = memberService;
        _dictService = dictService;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        Loaded += async (_, _) =>
        {
            await LoadDictsAsync();
            await LoadOrdersAsync();
        };
    }

    private async Task LoadDictsAsync()
    {
        if (_dictService is null) return;
        try
        {
            _paySubTagMap = await _dictService.GetActiveMapAsync(SystemDictService.DictPaySubTag);
            _payMethodMap = await _dictService.GetActiveMapAsync(SystemDictService.DictPayMethod);
        }
        catch { }
    }

    private async Task<List<string>> ResolveMemberLevelBadgesAsync(long memberId)
    {
        if (memberId <= 0) return [];
        if (_memberLevelCache.TryGetValue(memberId, out var cached)) return cached;
        if (_memberService is null) return [];
        try
        {
            var res = await _memberService.ListMembersAsync(new MemberQuery(null, null, null, null, Page: 1, Size: 500));
            foreach (var m in res.Items)
            {
                _memberLevelCache[m.Id] = m.BrandLevelDesc
                    .Select(kv => $"{kv.Key} {kv.Value}")
                    .ToList();
            }
            return _memberLevelCache.TryGetValue(memberId, out var badges) ? badges : [];
        }
        catch
        {
            return [];
        }
    }

    private async Task LoadOrdersAsync(string? selectOrderNo = null)
    {
        try
        {
            _allOrders = await _orderQuery.ListOrdersAsync(take: 500);
            ApplyFilterAndRender(selectOrderNo);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载销售单失败：{ex.Message}");
        }
    }

    private void ApplyFilterAndRender(string? selectOrderNo = null)
    {
        UpdateRangeButtonStyles();
        var cutoff = DateTime.Today.AddDays(-(_rangeDays - 1));
        var kw = SearchBox.Text.Trim();

        var filtered = _allOrders
            .Where(o => o.PaymentTime.ToLocalTime().Date >= cutoff)
            .Where(o => string.IsNullOrEmpty(kw) ||
                        o.OrderNo.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                        (o.MemberName ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var effectiveNet = filtered
            .Where(o => !string.Equals(o.Status, SalesOrder.StatusClosed, StringComparison.OrdinalIgnoreCase))
            .Sum(o => o.FinalSalesAmount);

        SummaryCountText.Text = $"{filtered.Count} 单";
        SummaryNetText.Text = $"¥{effectiveNet:N2}";
        ListFooterText.Text = $"--- 已加载全部 {filtered.Count} 笔订单 ---";

        var rows = filtered.Select(o => new OrderListItem(o)).ToList();
        OrderList.ItemsSource = rows;

        var target = !string.IsNullOrEmpty(selectOrderNo)
            ? rows.FirstOrDefault(x => string.Equals(x.OrderNo, selectOrderNo, StringComparison.Ordinal))
            : rows.FirstOrDefault();
        OrderList.SelectedItem = target;
        if (target is null)
        {
            _currentDetail = null;
            EmptyDetailText.Visibility = Visibility.Visible;
            DetailPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnOrderSelected(object sender, SelectionChangedEventArgs e)
    {
        if (OrderList.SelectedItem is not OrderListItem item) return;
        await LoadDetailAsync(item.OrderNo);
    }

    private async Task LoadDetailAsync(string orderNo)
    {
        try
        {
            _currentDetail = await _orderQuery.GetDetailAsync(orderNo);
            if (_currentDetail is null)
            {
                EmptyDetailText.Visibility = Visibility.Visible;
                DetailPanel.Visibility = Visibility.Collapsed;
                return;
            }

            EmptyDetailText.Visibility = Visibility.Collapsed;
            DetailPanel.Visibility = Visibility.Visible;

            var h = _currentDetail.Header;
            DetailOrderNoText.Text = $"单号：{h.OrderNo}";
            DetailMetaText.Text = $"创建时间：{h.PaymentTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}  |  操作人：{h.OperatorName ?? "收银员"}";

            var (stText, stColor) = ResolveStatus(h.Status);
            StatusBadgeText.Text = stText;
            StatusBadge.Background = new SolidColorBrush(stColor);

            var isGuest = h.MemberId <= 0 && (string.IsNullOrWhiteSpace(h.MemberName) || h.MemberName == "零售");
            if (isGuest)
            {
                DetailMemberText.Text = "姓名：零售   |   电话：-   |   身份：";
                DetailMemberBadges.ItemsSource = new[] { MemberBadgeVm.Neutral("普通散客") };
            }
            else
            {
                DetailMemberText.Text = $"姓名：{h.MemberName}   |   电话：{h.MemberPhone ?? "-"}   |   身份：";
                var badges = await ResolveMemberLevelBadgesAsync(h.MemberId);
                DetailMemberBadges.ItemsSource = badges.Count > 0
                    ? badges.Select(MemberBadgeVm.Green).ToList()
                    : [MemberBadgeVm.Neutral("普通会员")];
            }

            EqTotalText.Text = $"¥{h.TotalAmount:N2}";
            EqCouponText.Text = $"¥{h.ActualCouponDeduct:N2}";
            EqWaivedText.Text = $"¥{h.WaivedCouponAmount:N2}";
            EqVoucherText.Text = $"¥{h.UseVoucherAmount:N2}";
            EqManualText.Text = $"¥{h.ManualDiscountAmount:N2}";
            EqPayText.Text = $"¥{h.PayAmount:N2}";
            EqRefundText.Text = $"¥{h.RefundAmount:N2}";
            EqNetText.Text = $"¥{h.FinalSalesAmount:N2}";
            FooterNetText.Text = $"¥{h.FinalSalesAmount:N2}";

            var paySummary = _currentDetail.Payments.Count > 0
                ? string.Join("   |   ", _currentDetail.Payments.Select(p =>
                {
                    var methodName = _payMethodMap.TryGetValue(p.PayMethodCode, out var mn) ? mn : p.PayMethodName;
                    if (string.IsNullOrWhiteSpace(p.PayTag))
                    {
                        return $"{methodName}：¥{p.NetAmount:N2}";
                    }
                    var tagName = _paySubTagMap.TryGetValue(p.PayTag, out var tn) ? tn : p.PayTag;
                    return $"{methodName}（{tagName}）：¥{p.NetAmount:N2}";
                }))
                : "无实付资金记录";
            PayCompositionText.Text = $"实付资金组成：{paySummary}";

            var canFullRefund = string.Equals(h.Status, SalesOrder.StatusPaid, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(h.Status, SalesOrder.StatusPartialRefunded, StringComparison.OrdinalIgnoreCase);
            FullRefundBtn.IsEnabled = canFullRefund;

            LinesGrid.ItemsSource = _currentDetail.Lines.Select(l => new LineItemRow(l, canFullRefund)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载订单详情失败：{ex.Message}");
        }
    }

    private bool _isRefunding;

    private async void OnReprintClick(object sender, RoutedEventArgs e)
    {
        if (_currentDetail is null) return;
        try
        {
            var sent = await _receiptPrint.ReprintAsync(_currentDetail.Header.OrderNo);
            FeedbackBar.Show(sent ? FeedbackLevel.Success : FeedbackLevel.Warning,
                sent ? "小票已发送至默认热敏打印机。" : "未检测到可用默认打印机，已跳过补打。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"补打小票失败：{ex.Message}");
        }
    }

    private async void OnFullRefundClick(object sender, RoutedEventArgs e)
    {
        if (_isRefunding || _currentDetail is null) return;
        var orderNo = _currentDetail.Header.OrderNo;
        if (!PartialRefundDialog.ConfirmFullRefund(
                this, orderNo, _currentDetail.Header.FinalSalesAmount, out var reason, "前台整单退款"))
        {
            return;
        }

        _isRefunding = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            await _orderRefund.RefundAsync(new RefundRequest(
                orderNo,
                $"RF-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..28],
                FullRefund: true,
                Lines: null,
                RefundReason: reason ?? "前台整单退款"));
            FeedbackBar.Show(FeedbackLevel.Success, $"订单「{orderNo}」整单退款成功。");
            await LoadOrdersAsync(orderNo);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"整单退款失败：{ex.Message}");
        }
        finally
        {
            _isRefunding = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private async void OnLineRefundClick(object sender, RoutedEventArgs e)
    {
        if (_isRefunding || _currentDetail is null || sender is not Button { DataContext: LineItemRow row } btn) return;
        var orderNo = _currentDetail.Header.OrderNo;
        var detailLine = _currentDetail.Lines.FirstOrDefault(x => x.Id == row.DetailId);
        if (detailLine is null || detailLine.Quantity - detailLine.ReturnQuantity <= 0m)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "该商品已无可退数量。");
            return;
        }

        // 对齐原版：前台单品退货弹出统一星云弹窗，支持在 1 ~ 可退数量 之间自由选择退货件数与退款原因
        var dialog = new PartialRefundDialog(
            [detailLine],
            defaultSingleToOne: true,
            defaultReason: "前台单品退货",
            maxRefundableAmount: _currentDetail.Header.FinalSalesAmount)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true || dialog.Result is null || dialog.Result.Count == 0)
        {
            return;
        }

        _isRefunding = true;
        btn.IsEnabled = false;
        try
        {
            await _orderRefund.RefundAsync(new RefundRequest(
                orderNo,
                $"RF-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..28],
                FullRefund: false,
                Lines: dialog.Result,
                RefundReason: dialog.RefundReason ?? "前台单品退货"));
            FeedbackBar.Show(FeedbackLevel.Success, $"商品「{row.GoodsName}」退货成功。");
            await LoadOrdersAsync(orderNo);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"单品退货失败：{ex.Message}");
        }
        finally
        {
            _isRefunding = false;
            btn.IsEnabled = true;
        }
    }

    private void OnRangeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var days))
        {
            _rangeDays = days;
            ApplyFilterAndRender();
        }
    }

    private void UpdateRangeButtonStyles()
    {
        var primary = (Style)FindResource("PrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnToday.Style = _rangeDays == 1 ? primary : outline;
        Btn3Days.Style = _rangeDays == 3 ? primary : outline;
        Btn7Days.Style = _rangeDays == 7 ? primary : outline;
        Btn30Days.Style = _rangeDays == 30 ? primary : outline;
    }

    private static (string Text, Color Color) ResolveStatus(string? status) => (status ?? string.Empty).ToUpperInvariant() switch
    {
        SalesOrder.StatusPaid => ("已支付", Color.FromRgb(22, 163, 74)),
        SalesOrder.StatusPartialRefunded => ("部分退款", Color.FromRgb(217, 119, 6)),
        SalesOrder.StatusRefunded or SalesOrder.StatusReturn => ("已全额退款", Color.FromRgb(100, 116, 139)),
        SalesOrder.StatusClosed => ("已关闭", Color.FromRgb(148, 163, 184)),
        _ => (status ?? "未知", Color.FromRgb(100, 116, 139))
    };

    private void OnSearchClick(object sender, RoutedEventArgs e) => ApplyFilterAndRender();
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyFilterAndRender(); }

    private sealed class MemberBadgeVm(string text, Brush bg, Brush border, Brush fg)
    {
        private static readonly Brush GreenBg = Freeze(240, 253, 244);
        private static readonly Brush GreenBorder = Freeze(187, 247, 208);
        private static readonly Brush GreenFg = Freeze(21, 128, 61);
        private static readonly Brush NeutralBg = Freeze(241, 245, 249);
        private static readonly Brush NeutralBorder = Freeze(226, 232, 240);
        private static readonly Brush NeutralFg = Freeze(71, 85, 105);

        private static Brush Freeze(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public string Text { get; } = text;
        public Brush Background { get; } = bg;
        public Brush BorderBrush { get; } = border;
        public Brush Foreground { get; } = fg;

        public static MemberBadgeVm Green(string text) => new(text, GreenBg, GreenBorder, GreenFg);
        public static MemberBadgeVm Neutral(string text) => new(text, NeutralBg, NeutralBorder, NeutralFg);
    }

    private sealed class OrderListItem(OrderHeaderView o)
    {
        public string OrderNo => o.OrderNo;
        public string TimeShort => o.PaymentTime.ToLocalTime().ToString("HH:mm");
        public string DateShort => o.PaymentTime.ToLocalTime().ToString("MM-dd");
        public string MemberAndStatus => $"{(string.IsNullOrWhiteSpace(o.MemberName) ? "零售" : o.MemberName)} · {ResolveStatus(o.Status).Text}";
        public string NetAmountText => $"¥{o.FinalSalesAmount:N2}";
    }

    private sealed class LineItemRow(OrderDetailLineView l, bool orderRefundable)
    {
        public long DetailId => l.Id;
        public string GoodsName => l.GoodsName;
        public string GoodsBarcode => l.Barcode;
        public decimal GoodsPrice => l.GoodsPrice;
        public decimal ReturnableQty => Math.Max(0m, l.Quantity - l.ReturnQuantity);
        public string QtyStatusText => l.ReturnQuantity > 0m ? $"{l.Quantity:0.###}（退{l.ReturnQuantity:0.###}）" : $"{l.Quantity:0.###}";
        public decimal SubTotal => PosMath.RoundHalfUp(l.GoodsPrice * Math.Max(0m, l.Quantity - l.ReturnQuantity));
        public Visibility CanRefundVisibility => orderRefundable && ReturnableQty > 0m ? Visibility.Visible : Visibility.Collapsed;
    }
}
