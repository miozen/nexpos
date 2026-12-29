using NexPOS.Application.Abstractions;
using NexPOS.Domain.Members;

namespace NexPOS.Application.Members;

/// <summary>
/// 会员品牌等级自动晋升守卫（1:1 复刻 V1.0.14 MemberBrandBenefitLedgerService.activateTierIfHigher）：
/// 等级「只升不降」——仅当会员当前无该品牌等级，或目标等级排序高于当前等级时才执行晋升，绝不自动降级。
/// </summary>
internal static class MemberTierPromotionHelper
{
    public static async Task<bool> ActivateTierIfHigherAsync(
        IPersistenceSession db,
        long memberId,
        long brandId,
        string targetLevelCode,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (memberId <= 0 || brandId <= 0 || string.IsNullOrWhiteSpace(targetLevelCode))
        {
            return false;
        }

        var normalizedTarget = targetLevelCode.Trim();
        var brand = await db.FindProductBrandByIdAsync(brandId, ct);
        var brandKey = brandId.ToString();
        var existingLevels = await db.ListMemberBrandLevelsByMemberAsync(memberId, ct);
        var matched = existingLevels.FirstOrDefault(x =>
            string.Equals(x.Brand, brandKey, StringComparison.OrdinalIgnoreCase) ||
            (brand is not null && string.Equals(x.Brand, brand.Name, StringComparison.OrdinalIgnoreCase)));

        if (matched is null)
        {
            await db.AddMemberBrandLevelAsync(MemberBrandLevel.Create(memberId, brandKey, normalizedTarget, utcNow), ct);
            return true;
        }

        if (string.Equals(matched.LevelCode, normalizedTarget, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var currentRank = await ResolveRankAsync(db, brandId, matched.LevelCode, ct);
        var targetRank = await ResolveRankAsync(db, brandId, normalizedTarget, ct);
        if (currentRank.HasValue && targetRank.HasValue && targetRank.Value <= currentRank.Value)
        {
            // 等级只升不降：目标等级不高于当前等级时跳过晋升
            return false;
        }

        matched.UpdateLevel(normalizedTarget, utcNow);
        return true;
    }

    private static async Task<decimal?> ResolveRankAsync(IPersistenceSession db, long brandId, string levelCode, CancellationToken ct)
    {
        // 1. 优先按该品牌 TARGET 升级档位的达标金额作为等级权重（金额越高、等级越高）
        var tiers = await db.ListBrandBenefitTiersAsync(ct);
        var tierMatch = tiers
            .Where(t => t.BrandId == brandId &&
                        t.BenefitType == BrandBenefitTier.TypeTarget &&
                        string.Equals(t.UpgradeLevelCode, levelCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.TargetAmount)
            .FirstOrDefault();
        if (tierMatch is not null)
        {
            return tierMatch.TargetAmount;
        }

        // 2. 回退到全局会员等级字典 SortOrder（数值越大代表等级越高）
        var levels = await db.ListMemberLevelsAsync(ct);
        var levelMatch = levels.FirstOrDefault(l =>
            string.Equals(l.LevelCode, levelCode, StringComparison.OrdinalIgnoreCase));
        if (levelMatch is not null)
        {
            return levelMatch.SortOrder;
        }

        return null;
    }
}
