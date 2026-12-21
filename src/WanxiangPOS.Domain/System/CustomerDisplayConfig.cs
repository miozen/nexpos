using WanxiangPOS.Domain.Pos;
using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Domain.System;

/// <summary>
/// 客显副屏配置（对应旧版 SYSTEM_SETTING/customer_display，JSON 四项）。
/// 主键固定为 1。1:1 复刻 welcomeText/promoThreshold/promoTemplate/paymentCodes 四项。
/// </summary>
public sealed class CustomerDisplayConfig
{
    public const long SingletonId = 1;

    public long Id { get; private set; }
    /// <summary>待机欢迎语（旧版 welcomeText）。</summary>
    public string WelcomeText { get; private set; } = "欢迎光临";
    /// <summary>满减门槛提示（旧版 promoThreshold）。</summary>
    public string PromoThreshold { get; private set; } = "满额立减，详情请咨询收银员";
    /// <summary>促销轮播模板（旧版 promoTemplate），以 | 分隔多条轮播文案。</summary>
    public string PromoTemplate { get; private set; } = "欢迎光临|诚信经营|祝愿您购物愉快";
    /// <summary>支付面板展示的支付方式代码（旧版 paymentCodes），逗号分隔 CASH/BALANCE/AGGREGATE。</summary>
    public string PaymentCodes { get; private set; } = "CASH,BALANCE,AGGREGATE";
    public DateTime UpdatedAtUtc { get; private set; }

    private CustomerDisplayConfig()
    {
    }

    public static CustomerDisplayConfig CreateDefault(DateTime utcNow) => new()
    {
        Id = SingletonId,
        UpdatedAtUtc = utcNow
    };

    public void Update(
        string welcomeText,
        string promoThreshold,
        string promoTemplate,
        string paymentCodes,
        DateTime utcNow)
    {
        WelcomeText = Limit(welcomeText, 128, "欢迎语");
        PromoThreshold = Limit(promoThreshold, 256, "满减门槛提示");
        PromoTemplate = Limit(promoTemplate, 512, "促销模板");
        PaymentCodes = NormalizePaymentCodes(paymentCodes);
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
