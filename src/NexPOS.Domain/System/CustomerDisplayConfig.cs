using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 客显副屏配置（1:1 复刻旧版 SYSTEM_SETTING/customer_display 全部业务能力）：
/// 驱动总开关、海报轮播间隔(3-60s)、底部滚动欢迎语、门店海报素材库、待机轮播排期、
/// 收款码资产映射(名称/二维码图/设为默认)，并保留 P3 满减门槛/模板/支付方式编码兼容。
/// 主键固定为 1。
/// </summary>
public sealed class CustomerDisplayConfig
{
    public const long SingletonId = 1;

    public long Id { get; private set; }
    public bool Enabled { get; private set; } = true;
    public int IntervalSeconds { get; private set; } = 5;
    /// <summary>待机欢迎语（旧版 welcomeText）。</summary>
    public string WelcomeText { get; private set; } = "欢迎光临";
    /// <summary>满减门槛提示（旧版 promoThreshold）。</summary>
    public string PromoThreshold { get; private set; } = "满额立减，详情请咨询收银员";
    /// <summary>促销轮播模板（旧版 promoTemplate），以 | 分隔多条轮播文案。</summary>
    public string PromoTemplate { get; private set; } = "欢迎光临|诚信经营|祝愿您购物愉快";
    /// <summary>支付面板展示的支付方式代码，逗号分隔 CASH/BALANCE/AGGREGATE。</summary>
    public string PaymentCodes { get; private set; } = "CASH,BALANCE,AGGREGATE";
    /// <summary>门店海报素材库 JSON 数组（隔离 assets/display/ 相对路径列表）。</summary>
    public string LibraryJson { get; private set; } = "[]";
    /// <summary>待机轮播排期 JSON 数组（有序相对路径列表）。</summary>
    public string PlaylistJson { get; private set; } = "[]";
    /// <summary>收款码资产映射 JSON 数组（[{ name, imagePath, isDefault }]）。</summary>
    public string PaymentQrCodesJson { get; private set; } = "[]";
    public DateTime UpdatedAtUtc { get; private set; }

    private CustomerDisplayConfig()
    {
    }

    public static CustomerDisplayConfig CreateDefault(DateTime utcNow) => new()
    {
        Id = SingletonId,
        Enabled = true,
        IntervalSeconds = 5,
        LibraryJson = "[]",
        PlaylistJson = "[]",
        PaymentQrCodesJson = "[]",
        UpdatedAtUtc = utcNow
    };

    public void Update(
        string welcomeText,
        string promoThreshold,
        string promoTemplate,
        string paymentCodes,
        DateTime utcNow,
        bool? enabled = null,
        int? intervalSeconds = null,
        string? libraryJson = null,
        string? playlistJson = null,
        string? paymentQrCodesJson = null)
    {
        var interval = intervalSeconds ?? IntervalSeconds;
        if (interval is < 3 or > 60)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "海报轮播间隔必须在 3 到 60 秒之间。");
        }

        Enabled = enabled ?? Enabled;
        IntervalSeconds = interval;
        WelcomeText = Limit(welcomeText, 128, "欢迎语");
        PromoThreshold = Limit(promoThreshold, 256, "满减门槛提示");
        PromoTemplate = Limit(promoTemplate, 512, "促销模板");
        PaymentCodes = NormalizePaymentCodes(paymentCodes);
        if (libraryJson is not null) LibraryJson = string.IsNullOrWhiteSpace(libraryJson) ? "[]" : libraryJson;
        if (playlistJson is not null) PlaylistJson = string.IsNullOrWhiteSpace(playlistJson) ? "[]" : playlistJson;
        if (paymentQrCodesJson is not null) PaymentQrCodesJson = string.IsNullOrWhiteSpace(paymentQrCodesJson) ? "[]" : paymentQrCodesJson;
        UpdatedAtUtc = utcNow;
    }

    private static string NormalizePaymentCodes(string? paymentCodes)
    {
        if (string.IsNullOrWhiteSpace(paymentCodes))
        {
            return "CASH,BALANCE,AGGREGATE";
        }

        var codes = paymentCodes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant())
            .Where(x => PaymentMethod.FromCode(x) is not null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (codes.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "支付方式列表至少要包含一个有效支付方式。");
        }

        return string.Join(',', codes);
    }

    private static string Limit(string? value, int maxLength, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new BusinessException(BizErrorCode.ValidationFailed, $"{label}不得超过 {maxLength} 个字符。");
    }
}
