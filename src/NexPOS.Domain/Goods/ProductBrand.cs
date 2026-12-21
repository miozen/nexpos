using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 商品品牌档案（对应旧版 gms_brand，单店去租户）。与 System.BrandConfig 品牌定价策略区分：
/// 本实体描述商品归属的品牌，并承载旧版 sys_brand_config 按品牌ID绑定的定价策略
/// （CouponEnabled 价+券双轨开关、LevelCodes 开放的会员等级），供商品编辑弹窗动态生成价格矩阵。
/// </summary>
public sealed class ProductBrand
{
    public long Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Logo { get; private set; }
    public string? Description { get; private set; }
    public bool CouponEnabled { get; private set; }
    public string LevelCodes { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private ProductBrand()
    {
    }

    public static ProductBrand Create(string name, string? logo, string? description, DateTime utcNow)
    {
        var brand = new ProductBrand { CreatedAtUtc = utcNow };
        brand.Update(name, logo, description, utcNow);
        return brand;
    }

    /// <summary>为 P6 历史数据导入保留原始主键与定价策略。</summary>
    public static ProductBrand Restore(
        long id, string name, string? logo, string? description,
        bool couponEnabled, string? levelCodes, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var brand = new ProductBrand
        {
            Id = id,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = updatedAtUtc
        };
        brand.Update(name, logo, description, updatedAtUtc);
        brand.SetPricingPolicy(couponEnabled, levelCodes, updatedAtUtc);
        brand.Id = id;
        return brand;
    }

    public void Update(string name, string? logo, string? description, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 16)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "品牌名称不能为空且不得超过 16 个字符。");
        }

        Name = name.Trim();
        Logo = NormalizeOptional(logo, 255);
        Description = NormalizeOptional(description, 500);
        UpdatedAtUtc = utcNow;
    }

    /// <summary>设置品牌定价策略：券双轨开关与该品牌开放的会员等级码集合。</summary>
    public void SetPricingPolicy(bool couponEnabled, string? levelCodes, DateTime utcNow)
    {
        LevelCodes = NormalizeLevelCodes(levelCodes);
        CouponEnabled = couponEnabled;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>解析开放的等级码集合（统一大写、去重、保序）。</summary>
    public IReadOnlyList<string> GetOpenLevels()
    {
        if (string.IsNullOrWhiteSpace(LevelCodes))
        {
            return Array.Empty<string>();
        }

        return LevelCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string NormalizeLevelCodes(string? levelCodes)
    {
        if (string.IsNullOrWhiteSpace(levelCodes))
        {
            return string.Empty;
        }

        var codes = levelCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (codes.Count == 0)
        {
            return string.Empty;
        }

        if (codes.Any(x => x.Length > 32) || codes.Count > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级码过长或数量超过 50 个。");
        }

        return string.Join(',', codes);
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new BusinessException(BizErrorCode.ValidationFailed, $"输入内容不得超过 {maxLength} 个字符。");
    }
}
