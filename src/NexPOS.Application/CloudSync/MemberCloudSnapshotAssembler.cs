using System.Globalization;
using NexPOS.Application.Abstractions;

namespace NexPOS.Application.CloudSync;

/// <summary>
/// 从本地 SQLite 只读组装会员当前云端快照（不含订单/流水/成本）。
/// </summary>
public sealed class MemberCloudSnapshotAssembler
{
    public async Task<Dictionary<long, MemberCloudSnapshot>> AssembleBatchAsync(
        IPersistenceSession session,
        IReadOnlyCollection<long> memberIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<long, MemberCloudSnapshot>();
        var distinctIds = memberIds.Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            return result;
        }

        // STAB-11: 整批只加载一次公共字典与目录表，消除 50× N+1 全表扫描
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

        var rules = await session.ListCouponRulesAsync(ct);
        var ruleNameById = rules.ToDictionary(x => x.Id, x => x.Name);
        var ruleValidDaysById = rules.ToDictionary(x => x.Id, x => x.ValidDays);
        var nowUtc = DateTime.UtcNow;

        var products = await session.ListProductsAsync(ct);
        var goodsNameById = products.ToDictionary(x => x.Id, x => x.Name);

        var allBrandLevels = (await session.ListMemberBrandLevelsAsync(ct))
            .GroupBy(x => x.MemberId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var allQtyRights = (await session.ListMemberQuantityRightsAsync(ct))
            .GroupBy(x => x.MemberId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var allAmtRights = (await session.ListMemberAmountRightsAsync(ct))
            .GroupBy(x => x.MemberId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var allTargetPlans = (await session.ListMemberTargetPlansAsync(ct))
            .GroupBy(x => x.MemberId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var memberId in distinctIds)
        {
            var member = await session.FindMemberByIdAsync(memberId, ct);
            if (member is null)
            {
                continue;
            }

            var brandLevelsRaw = allBrandLevels.TryGetValue(memberId, out var bl) ? bl : [];
            var brandLevels = new Dictionary<string, string>(StringComparer.Ordinal);
            var brandLevelDescriptions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in brandLevelsRaw)
            {
                if (string.IsNullOrWhiteSpace(row.Brand)) continue;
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
            // D-042 / L-14: 云端快照同样过滤已过期满减券，确保会员端展示与收银可用张数一致
            var unusedCoupons = unusedCouponsRaw
                .Where(x => !ruleValidDaysById.TryGetValue(x.RuleId, out var vd) || vd <= 0 || x.GetTime.AddDays(vd) >= nowUtc)
                .GroupBy(x => x.RuleId)
                .Select(g => new MemberCloudCouponWallet(
                    g.Key,
                    ruleNameById.TryGetValue(g.Key, out var rName) ? rName : null,
                    g.LongCount()))
                .ToList();

            var qtyRightsRaw = allQtyRights.TryGetValue(memberId, out var qr) ? qr : [];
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

            var amountRightsRaw = allAmtRights.TryGetValue(memberId, out var ar) ? ar : [];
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

            var targetPlansRaw = allTargetPlans.TryGetValue(memberId, out var tp) ? tp : [];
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

            result[memberId] = new MemberCloudSnapshot(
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

        return result;
    }

    public async Task<MemberCloudSnapshot?> AssembleAsync(IPersistenceSession session, long memberId, CancellationToken ct = default)
    {
        if (memberId <= 0)
        {
            return null;
        }

        var map = await AssembleBatchAsync(session, [memberId], ct);
        return map.TryGetValue(memberId, out var snapshot) ? snapshot : null;
    }
}
