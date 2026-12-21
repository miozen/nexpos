using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 会员等级价矩阵（对应旧版 pos_sku_level_price）：某商品在某会员等级下的特权价与券额度。
/// 券额是否有效由所属品牌的 BrandConfig.CouponEnabled 决定（D-04 口径），本实体仅存配置值。
/// </summary>
public sealed class SkuLevelPrice
{
    public long Id { get; private set; }
    public long SkuId { get; private set; }
    public string LevelCode { get; private set; } = string.Empty;
    public decimal MemberPrice { get; private set; }
    public decimal MemberCoupon { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private SkuLevelPrice()
    {
    }

    public static SkuLevelPrice Create(long skuId, string levelCode, decimal memberPrice, decimal memberCoupon, DateTime utcNow)
    {
        if (skuId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品 ID 必须为正数。");
        }

        var price = new SkuLevelPrice();
        price.Update(levelCode, memberPrice, memberCoupon, utcNow);
        price.SkuId = skuId;
        return price;
    }

    /// <summary>为 P6 历史数据导入保留原始主键与 SKU 关联。</summary>
    public static SkuLevelPrice Restore(long id, long skuId, string levelCode, decimal memberPrice, decimal memberCoupon, DateTime utcNow)
    {
        var price = Create(skuId, levelCode, memberPrice, memberCoupon, utcNow);
        price.Id = id;
        return price;
    }

    public void Update(string levelCode, decimal memberPrice, decimal memberCoupon, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(levelCode) || levelCode.Trim().Length > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级编码不能为空且不得超过 50 个字符。");
        }

        LevelCode = levelCode.Trim().ToUpperInvariant();
        MemberPrice = RequireNonNegative(memberPrice, "会员价");
        MemberCoupon = RequireNonNegative(memberCoupon, "会员券额度");
        UpdatedAtUtc = utcNow;
    }

    private static decimal RequireNonNegative(decimal value, string label)
    {
        var normalized = PosMath.RoundHalfUp(value, PosMath.MoneyScale);
        if (normalized < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{label}不能为负数。");
        }

        return normalized;
    }
}
