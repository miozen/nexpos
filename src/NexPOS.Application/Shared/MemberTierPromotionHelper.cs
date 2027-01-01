using NexPOS.Application.Abstractions;
using NexPOS.Domain.Members;

namespace NexPOS.Application.Shared;

/// <summary>
/// 会员品牌等级自动晋升守卫（1:1 复刻 V1.0.14 MemberBrandBenefitLedgerService.activateTierIfHigher）：
/// 等级「只升不降」——仅当会员当前无该品牌等级，或目标等级排序高于当前等级时才执行晋升，绝不自动降级。
/// 上移至 Application.Shared 供 Pos 与 Members 共同单向依赖，消除跨领域双向引用。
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

        // STAB-06: 仅在同一量纲内比较等级权重（两者皆有 TARGET 档位比达标金额，否则统一回退到全局字典 SortOrder），
        // 严禁拿 TargetAmount(500) 和 SortOrder(10) 跨量纲比较导致高阶会员被误降级！
        if (!await IsTargetHigherAsync(db, brandId, matched.LevelCode, normalizedTarget, ct))
        {
            return false;
        }

        matched.UpdateLevel(normalizedTarget, utcNow);
        // STAB-06: ListMemberBrandLevelsByMemberAsync 使用 AsNoTracking()，必须显式 Update 才能落库！
        await db.UpdateMemberBrandLevelAsync(matched, ct);
        return true;
    }

    private static async Task<bool> IsTargetHigherAsync(
        IPersistenceSession db, long brandId, string currentLevelCode, string targetLevelCode, CancellationToken ct)
    {
        var tiers = await db.ListBrandBenefitTiersAsync(ct);
        var brandTargetTiers = tiers
            .Where(t => t.BrandId == brandId && t.BenefitType == BrandBenefitTier.TypeTarget)
            .ToList();

        var curTier = brandTargetTiers
            .Where(t => string.Equals(t.UpgradeLevelCode, currentLevelCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.TargetAmount)
            .FirstOrDefault();
        var tgtTier = brandTargetTiers
            .Where(t => string.Equals(t.UpgradeLevelCode, targetLevelCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.TargetAmount)
            .FirstOrDefault();

        if (curTier is not null && tgtTier is not null)
        {
            return tgtTier.TargetAmount > curTier.TargetAmount;
        }

        var levels = await db.ListMemberLevelsAsync(ct);
        var curLevel = levels.FirstOrDefault(l => string.Equals(l.LevelCode, currentLevelCode, StringComparison.OrdinalIgnoreCase));
        var tgtLevel = levels.FirstOrDefault(l => string.Equals(l.LevelCode, targetLevelCode, StringComparison.OrdinalIgnoreCase));
        if (curLevel is not null && tgtLevel is not null)
        {
            return tgtLevel.SortOrder > curLevel.SortOrder;
        }

        return true;
    }
}
