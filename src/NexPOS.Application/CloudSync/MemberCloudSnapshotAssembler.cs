using System.Globalization;
using NexPOS.Application.Abstractions;

namespace NexPOS.Application.CloudSync;

/// <summary>
/// 从本地 SQLite 只读组装会员当前云端快照（不含订单/流水/成本）。
/// </summary>
public sealed class MemberCloudSnapshotAssembler
{
    public async Task<MemberCloudSnapshot?> AssembleAsync(IPersistenceSession session, long memberId, CancellationToken ct = default)
    {
        if (memberId <= 0)
        {
            return null;
        }

        var member = await session.FindMemberByIdAsync(memberId, ct);
        if (member is null)
        {
            return null;
        }

        var brandLevelsRaw = (await session.ListMemberBrandLevelsAsync(ct))
            .Where(x => x.MemberId == memberId)
            .ToList();
        var brands = await session.ListProductBrandsAsync(ct);
        var brandNameById = brands.ToDictionary(x => x.Id.ToString(CultureInfo.InvariantCulture), x => x.Name, StringComparer.Ordinal);

        var dictDetails = await session.ListSysDictDetailsAsync("memberType", ct);
        var memberLevels = await session.ListMemberLevelsAsync(ct);
        var levelNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lv in memberLevels)
        {
            if (!string.IsNullOrWhiteSpace(lv.LevelCode))
            {
                levelNameMap[lv.LevelCode.Trim()] = string.IsNullOrWhiteSpace(lv.DisplayName) ? lv.LevelCode.Trim() : lv.DisplayName.Trim();
            }
        }
        foreach (var d in dictDetails)
        {
            if (!string.IsNullOrWhiteSpace(d.Value) && !string.IsNullOrWhiteSpace(d.CnDesc))
            {
                levelNameMap[d.Value.Trim()] = d.CnDesc.Trim();
            }
        }

        var brandLevels = new Dictionary<string, string>(StringComparer.Ordinal);
        var brandLevelDescriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in brandLevelsRaw)
        {
            if (string.IsNullOrWhiteSpace(row.Brand))
            {
                continue;
            }

            var brandKey = row.Brand.Trim();
            var levelCode = row.LevelCode?.Trim() ?? string.Empty;
            brandLevels[brandKey] = levelCode;

            var brandDisplay = brandNameById.TryGetValue(brandKey, out var bName) ? bName : "未知品牌";
            var levelDisplay = !string.IsNullOrWhiteSpace(levelCode) && levelNameMap.TryGetValue(levelCode, out var lName)
                ? lName
                : levelCode;
            brandLevelDescriptions[brandDisplay] = levelDisplay;
        }

        var unusedCouponsRaw = await session.ListUnusedMemberCouponsByMemberAsync(memberId, ct);
        var rules = await session.ListCouponRulesAsync(ct);
        var ruleNameById = rules.ToDictionary(x => x.Id, x => x.Name);
        var unusedCoupons = unusedCouponsRaw
            .GroupBy(x => x.RuleId)
            .Select(g => new MemberCloudCouponWallet(
                g.Key,
                ruleNameById.TryGetValue(g.Key, out var rName) ? rName : null,
                g.LongCount()))
            .ToList();

        var qtyRightsRaw = (await session.ListMemberQuantityRightsAsync(ct))
            .Where(x => x.MemberId == memberId)
            .ToList();
        var products = await session.ListProductsAsync(ct);
        var goodsNameById = products.ToDictionary(x => x.Id, x => x.Name);
        var quantityRights = qtyRightsRaw
            .Select(r => new MemberCloudQuantityRight(
                r.Id,
                r.BrandId > 0 ? r.BrandId.ToString(CultureInfo.InvariantCulture) : null,
                r.GoodsId ?? 0L,
                !string.IsNullOrWhiteSpace(r.GoodsName)
                    ? r.GoodsName
                    : (r.GoodsId.HasValue && goodsNameById.TryGetValue(r.GoodsId.Value, out var gName) ? gName : null),
                (int)Math.Truncate(r.RemainingQty),
                r.Status))
            .ToList();

        var amountRightsRaw = (await session.ListMemberAmountRightsAsync(ct))
            .Where(x => x.MemberId == memberId)
            .ToList();
        var amountRights = amountRightsRaw
            .Select(r => new MemberCloudAmountRight(
                r.Id,
                r.BrandId > 0 ? r.BrandId.ToString(CultureInfo.InvariantCulture) : null,
                r.PackageId?.ToString(CultureInfo.InvariantCulture),
                r.PackageName,
                null,
                r.RemainingAmount,
                r.Status))
            .ToList();

        var targetPlansRaw = (await session.ListMemberTargetPlansAsync(ct))
            .Where(x => x.MemberId == memberId)
            .ToList();
        var targetPlans = targetPlansRaw
            .Select(r => new MemberCloudTargetPlan(
                r.Id,
                r.BrandId > 0 ? r.BrandId.ToString(CultureInfo.InvariantCulture) : null,
                r.BrandId > 0 && brandLevels.TryGetValue(r.BrandId.ToString(CultureInfo.InvariantCulture), out var curLv) ? curLv : null,
                r.UpgradeLevelCode,
                string.IsNullOrWhiteSpace(r.PlanName) ? r.UpgradeLevelCode : r.PlanName,
                r.UpgradeLevelCode,
                r.TargetAmount,
                r.CurrentAmount,
                Math.Max(0m, r.TargetAmount - r.CurrentAmount),
                r.Status))
            .ToList();

        return new MemberCloudSnapshot(
            MemberId: member.Id,
            Status: member.Deleted ? "DELETED" : "ACTIVE",
            MergedToMemberId: member.MergedToMemberId,
            Code: member.Code,
            Name: member.Name,
            Phone: member.Phone,
            Type: member.Type,
            Balance: member.Balance,
            CouponBalance: member.Coupon,
            SourceUpdatedAtUtc: member.UpdateTime,
            BrandLevels: brandLevels,
            BrandLevelDescriptions: brandLevelDescriptions,
            UnusedCoupons: unusedCoupons,
            QuantityRights: quantityRights,
            AmountRights: amountRights,
            TargetPlans: targetPlans);
    }
}
