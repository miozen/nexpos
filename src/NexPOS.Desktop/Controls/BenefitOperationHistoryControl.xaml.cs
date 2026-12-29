using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Desktop.Members;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 三类权益通用办理流水组件（1:1 对齐 V1.0.14 BenefitOperationHistory.vue）：
/// 支持 10/20 条切换，点击关联单据号直查 ORDER / QUANTITY_PICKUP / AMOUNT_PICKUP / AMOUNT_RECEIPT / TARGET_RECEIPT 详情。
/// </summary>
public partial class BenefitOperationHistoryControl : UserControl
{
    private static readonly SolidColorBrush PositiveBrush = FreezeBrush("#059669");
    private static readonly SolidColorBrush NegativeBrush = FreezeBrush("#DC2626");
    private static readonly SolidColorBrush NeutralBrush = FreezeBrush("#64748B");

    private MemberAssetBenefitService? _assetService;
    private OrderQueryService? _orderQueryService;
    private CurrentUserSession? _session;
    private bool _useCashierSession;
    private long _memberId;
    private string _benefitType = string.Empty;
    private int _limit = 10;

    public event Action<string>? ErrorOccurred;

    public BenefitOperationHistoryControl()
    {
        InitializeComponent();
    }

    public void Configure(
        MemberAssetBenefitService assetService,
        OrderQueryService? orderQueryService,
        CurrentUserSession session,
        bool useCashierSession)
    {
        _assetService = assetService;
        _orderQueryService = orderQueryService;
        _session = session;
        _useCashierSession = useCashierSession;
    }

    public async Task LoadAsync(long memberId, string benefitType)
    {
        _memberId = memberId;
        _benefitType = benefitType;
        if (_assetService is null || memberId <= 0)
        {
            HistoryGrid.ItemsSource = null;
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            List<BenefitOperationHistoryItemDto> items;
            using (_useCashierSession ? null : _session?.BeginAdminScope())
            {
                items = await _assetService.ListOperationHistoryAsync(memberId, benefitType, _limit);
            }

            var rows = items.Select(x => new HistoryRow(x)).ToList();
            HistoryGrid.ItemsSource = rows;
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke($"加载办理流水失败：{ex.Message}");
        }
    }

    private void OnToggleLimitClick(object sender, RoutedEventArgs e)
    {
        _limit = _limit == 10 ? 20 : 10;
        ToggleLimitButton.Content = _limit == 10 ? "查看 20 条" : "显示 10 条";
        _ = LoadAsync(_memberId, _benefitType);
    }

    private async void OnOpenReferenceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HistoryRow row } || _assetService is null)
        {
            return;
        }

        var refNo = row.Source.ReferenceNo;
        var target = row.Source.DetailTarget;
        if (string.IsNullOrWhiteSpace(refNo) || string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        var owner = Window.GetWindow(this);
        try
        {
            if (target == "ORDER")
            {
                if (_orderQueryService is null)
                {
                    ErrorOccurred?.Invoke("当前窗口未注入订单查询服务，无法打开订单详情。");
                    return;
                }

                OrderDetailView? detail;
                using (_useCashierSession ? null : _session?.BeginAdminScope())
                {
                    detail = await _orderQueryService.GetDetailAsync(refNo);
                }

                if (detail is null)
                {
                    ErrorOccurred?.Invoke($"未找到订单：{refNo}");
                    return;
                }

                new OrderDetailWindow(detail) { Owner = owner }.ShowDialog();
                return;
            }

            if (target is "QUANTITY_PICKUP" or "AMOUNT_PICKUP")
            {
                BenefitPickupReceiptDto pickup;
                using (_useCashierSession ? null : _session?.BeginAdminScope())
                {
                    pickup = target == "QUANTITY_PICKUP"
                        ? await _assetService.GetQuantityPickupReceiptAsync(refNo)
                        : await _assetService.GetAmountPickupReceiptAsync(refNo);
                }

                new BenefitPickupReceiptWindow(pickup) { Owner = owner }.ShowDialog();
                return;
            }

            if (target is "AMOUNT_RECEIPT" or "TARGET_RECEIPT")
            {
                BenefitReceiptDetailDto receipt;
                using (_useCashierSession ? null : _session?.BeginAdminScope())
                {
                    receipt = await _assetService.GetBenefitReceiptDetailAsync(
                        target == "AMOUNT_RECEIPT" ? "AMOUNT" : "TARGET", refNo);
                }

                new BenefitReceiptDetailWindow(receipt) { Owner = owner }.ShowDialog();
            }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke($"获取关联单据失败：{ex.Message}");
        }
    }

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private sealed class HistoryRow
    {
        private static readonly HashSet<string> ClickableTargets = new(StringComparer.OrdinalIgnoreCase)
        {
            "ORDER", "QUANTITY_PICKUP", "AMOUNT_PICKUP", "AMOUNT_RECEIPT", "TARGET_RECEIPT"
        };

        public HistoryRow(BenefitOperationHistoryItemDto source) => Source = source;
        public BenefitOperationHistoryItemDto Source { get; }
        public string TimeText => Source.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string SubjectName => Source.SubjectName;
        public string ActionName => Source.ActionName;
        public string DeltaText => $"{(Source.Delta > 0m ? "+" : string.Empty)}{Source.Delta:0.##}{Source.Unit}";
        public Brush DeltaBrush => Source.Delta > 0m ? PositiveBrush : (Source.Delta < 0m ? NegativeBrush : NeutralBrush);
        public string AfterText => $"{Source.AfterValue:0.##}{Source.Unit}";
        public string ReferenceNo => Source.ReferenceNo ?? string.Empty;
        public bool IsClickable => !string.IsNullOrWhiteSpace(Source.ReferenceNo) && ClickableTargets.Contains(Source.DetailTarget);
        public Visibility LinkVisibility => IsClickable ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlainVisibility => IsClickable ? Visibility.Collapsed : Visibility.Visible;
        public string PlainReferenceText => string.IsNullOrWhiteSpace(Source.ReferenceNo) ? string.Empty : Source.ReferenceNo;
        public string OperatorName => Source.OperatorName;
    }
}
