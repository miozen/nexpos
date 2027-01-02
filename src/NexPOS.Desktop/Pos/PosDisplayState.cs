using CommunityToolkit.Mvvm.ComponentModel;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 进程内主副屏共享状态模型：MainWindow 与 CustomerDisplayWindow 绑定同一实例，不走本地网络端口。
/// </summary>
public sealed partial class PosDisplayState : ObservableObject
{
    [ObservableProperty]
    private string _storeName = "NexPOS 门店";

    [ObservableProperty]
    private string _storeCode = "store-01";

    [ObservableProperty]
    private string _environmentName = "Production";

    [ObservableProperty]
    private string _databasePath = string.Empty;

    [ObservableProperty]
    private string _backupDirectory = string.Empty;

    [ObservableProperty]
    private string _logsDirectory = string.Empty;

    [ObservableProperty]
    private string _journalMode = string.Empty;

    [ObservableProperty]
    private int _synchronousMode;

    [ObservableProperty]
    private string _currentMigration = string.Empty;

    [ObservableProperty]
    private bool _hasSecondaryDisplay;

    [ObservableProperty]
    private string _displayTopologySummary = "正在探测显示拓扑...";

    [ObservableProperty]
    private bool _isManualPreviewOpen;

    [ObservableProperty]
    private int _schedulerTickCount;

    [ObservableProperty]
    private string _lastHeartbeatText = "尚未触发";

    [ObservableProperty]
    private string _statusBanner = "运行底座已就绪";

    // ===== P3 客显副屏三态（D-027 #6：按旧版完整复制）=====
    /// <summary>客显状态：STANDBY / CASHIER / SUCCESS。</summary>
    [ObservableProperty]
    private string _displayMode = "STANDBY";

    /// <summary>购物车镜像文本（CASHIER 态展示）。</summary>
    [ObservableProperty]
    private string _cartMirrorText = string.Empty;

    /// <summary>满减门槛提示。</summary>
    [ObservableProperty]
    private string _promoThresholdText = string.Empty;

    /// <summary>支付面板主文案（按 change/aggregate/已付清/还差 优先级）。</summary>
    [ObservableProperty]
    private string _paymentPromptText = string.Empty;

    /// <summary>支付面板金额。</summary>
    [ObservableProperty]
    private decimal _paymentPromptAmount;

    /// <summary>支付成功金额（SUCCESS 态展示）。</summary>
    [ObservableProperty]
    private decimal _successAmount;

    /// <summary>待机欢迎语（可由 customer_display 配置覆盖）。</summary>
    [ObservableProperty]
    private string _welcomeText = "欢迎光临";

    /// <summary>当前绑定会员脱敏姓名（如 "绿**"；散客为空）。</summary>
    [ObservableProperty]
    private string _maskedMemberName = string.Empty;

    /// <summary>结构化购物车行列表（供 1:1 客显卡片展示原价划线/会员价/小计）。</summary>
    [ObservableProperty]
    private IReadOnlyList<DisplayCartLineItem> _cartLines = [];

    /// <summary>最近添加或修改数量的商品行索引（用于副屏自动滚动定位，-1 表示滚到底部）。</summary>
    [ObservableProperty]
    private int _activeLineIndex = -1;

    /// <summary>主屏购物车手动滚动比例（0.0 ~ 1.0，-1 表示未接管；仅轻量同步副屏滚动条，不触发重绘）。</summary>
    [ObservableProperty]
    private double _cartScrollRatio = -1.0;

    /// <summary>客显配置版本号：后台保存配置时递增，通知真实副屏热更新海报/收款码/欢迎语。</summary>
    [ObservableProperty]
    private int _configVersion;

    public void NotifyConfigChanged() => ConfigVersion++;

    public static string MaskMemberName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var trimmed = name.Trim();
        return trimmed.Length <= 1 ? trimmed + "**" : trimmed[..1] + "**";
    }

    public string CustomerGreeting => $"欢迎光临 {StoreName}";

    /// <summary>进入购物车镜像态（CASHIER）。</summary>
    public void ShowCashier(string cartMirror, string promoThreshold, string paymentPrompt, decimal promptAmount)
    {
        DisplayMode = "CASHIER";
        CartMirrorText = cartMirror;
        PromoThresholdText = promoThreshold;
        PaymentPromptText = paymentPrompt;
        PaymentPromptAmount = promptAmount;
    }

    /// <summary>进入待机态（STANDBY）。</summary>
    public void ShowStandby()
    {
        DisplayMode = "STANDBY";
        CartMirrorText = string.Empty;
        PromoThresholdText = string.Empty;
        PaymentPromptText = string.Empty;
        PaymentPromptAmount = 0m;
    }

    /// <summary>进入支付成功态（SUCCESS），由调用方安排 3 秒后回 STANDBY。</summary>
    public void ShowPaySuccess(decimal amount)
    {
        DisplayMode = "SUCCESS";
        SuccessAmount = amount;
    }

    partial void OnStoreNameChanged(string value)
    {
        OnPropertyChanged(nameof(CustomerGreeting));
    }
}

public sealed record DisplayCartLineItem(
    string Name,
    decimal Quantity,
    decimal OriginalPrice,
    decimal ActualPrice,
    decimal SubTotal);
