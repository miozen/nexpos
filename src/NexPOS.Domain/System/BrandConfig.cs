using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>品牌定价策略配置（对应旧版 sys_brand_config 的单店部分）。</summary>
public sealed class BrandConfig
{
    public long Id { get; private set; }
    public string BrandCode { get; private set; } = string.Empty;
    public string BrandName { get; private set; } = string.Empty;
    public bool CouponEnabled { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private BrandConfig()
    {
    }

    public static BrandConfig Create(string brandCode, string brandName, bool couponEnabled, DateTime utcNow)
    {
        var config = new BrandConfig();
        config.Update(brandCode, brandName, couponEnabled, utcNow);
        return config;
    }

    public void Update(string brandCode, string brandName, bool couponEnabled, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(brandCode) || brandCode.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "品牌编码不能为空且不得超过 64 个字符。");
        }

        if (string.IsNullOrWhiteSpace(brandName) || brandName.Trim().Length > 128)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "品牌名称不能为空且不得超过 128 个字符。");
        }

        BrandCode = brandCode.Trim().ToUpperInvariant();
        BrandName = brandName.Trim();
        CouponEnabled = couponEnabled;
        UpdatedAtUtc = utcNow;
    }
}
