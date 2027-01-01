using Microsoft.EntityFrameworkCore;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>EfPersistenceSession 分部实现：会员储值、满减券、权益档位/包与数量/金额/升级计划权益。</summary>
internal sealed partial class EfPersistenceSession
{
    // R3.6 会员资产与复杂权益
    public Task<RechargeOrder?> FindRechargeOrderByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.RechargeOrders.FirstOrDefaultAsync(x => x.OrderNo == orderNo, ct);

    public async Task AddRechargeOrderAsync(RechargeOrder order, CancellationToken ct = default)
        => await _dbContext.RechargeOrders.AddAsync(order, ct);

    public Task<List<MemberCoupon>> ListMemberCouponsBySourceOrderNoAsync(string sourceOrderNo, CancellationToken ct = default)
        => _dbContext.MemberCoupons.Where(x => x.SourceOrderNo == sourceOrderNo).OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberCoupon>> ListUnusedMemberCouponsByRuleAsync(long memberId, long ruleId, int take, CancellationToken ct = default)
        => _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.RuleId == ruleId && x.Status == "UNUSED")
            .OrderByDescending(x => x.GetTime).ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(ct);

    public Task<List<CouponRule>> ListCouponRulesAsync(CancellationToken ct = default)
        => _dbContext.CouponRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<CouponRule?> FindCouponRuleByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.CouponRules.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddCouponRuleAsync(CouponRule rule, CancellationToken ct = default)
        => await _dbContext.CouponRules.AddAsync(rule, ct);

    public Task RemoveCouponRuleAsync(CouponRule rule, CancellationToken ct = default)
    {
        _dbContext.CouponRules.Remove(rule);
        return Task.CompletedTask;
    }

    public Task<int> CountMemberCouponsByRuleAsync(long ruleId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.CountAsync(x => x.RuleId == ruleId, ct);

    public Task<List<MemberCoupon>> ListUnusedMemberCouponsByMemberAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.AsNoTracking()
            .Where(x => x.MemberId == memberId && x.Status == "UNUSED")
            .OrderBy(x => x.GetTime).ThenBy(x => x.Id)
            .ToListAsync(ct);

    public Task<List<BrandBenefitTier>> ListBrandBenefitTiersAsync(CancellationToken ct = default)
        => _dbContext.BrandBenefitTiers.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<BrandBenefitTier?> FindBrandBenefitTierByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.BrandBenefitTiers.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default)
        => await _dbContext.BrandBenefitTiers.AddAsync(tier, ct);

    public Task RemoveBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default)
    {
        _dbContext.BrandBenefitTiers.Remove(tier);
        return Task.CompletedTask;
    }

    public Task<List<BrandAmountPackage>> ListBrandAmountPackagesAsync(CancellationToken ct = default)
        => _dbContext.BrandAmountPackages.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<BrandAmountPackage?> FindBrandAmountPackageByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.BrandAmountPackages.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default)
        => await _dbContext.BrandAmountPackages.AddAsync(pkg, ct);

    public Task RemoveBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default)
    {
        _dbContext.BrandAmountPackages.Remove(pkg);
        return Task.CompletedTask;
    }

    public Task<MemberQuantityRight?> FindMemberQuantityRightByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberQuantityRight?> FindMemberQuantityRightByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public async Task AddMemberQuantityRightAsync(MemberQuantityRight right, CancellationToken ct = default)
        => await _dbContext.MemberQuantityRights.AddAsync(right, ct);

    public async Task AddMemberQuantityRightLogAsync(MemberQuantityRightLog log, CancellationToken ct = default)
        => await _dbContext.MemberQuantityRightLogs.AddAsync(log, ct);

    public Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsAsync(long rightId, CancellationToken ct = default)
        => _dbContext.MemberQuantityRightLogs.AsNoTracking().Where(x => x.RightId == rightId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberQuantityRightLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<MemberQuantityPickup?> FindMemberQuantityPickupByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberQuantityPickups.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberQuantityPickup?> FindMemberQuantityPickupByNoAsync(string pickupNo, CancellationToken ct = default)
        => _dbContext.MemberQuantityPickups.AsNoTracking().FirstOrDefaultAsync(x => x.PickupNo == pickupNo, ct);

    public Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default)
    {
        var prefix = pickupNo + "-";
        return _dbContext.MemberQuantityPickups.AsNoTracking()
            .Where(x => x.PickupNo == pickupNo || x.PickupNo.StartsWith(prefix))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => rightId.HasValue
            ? _dbContext.MemberQuantityPickups.AsNoTracking().Where(x => x.RightId == rightId.Value).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct)
            : _dbContext.MemberQuantityPickups.AsNoTracking().OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public async Task AddMemberQuantityPickupAsync(MemberQuantityPickup pickup, CancellationToken ct = default)
        => await _dbContext.MemberQuantityPickups.AddAsync(pickup, ct);

    public Task<MemberAmountRight?> FindMemberAmountRightByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberAmountRights.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberAmountRight?> FindMemberAmountRightByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberAmountRights.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public async Task AddMemberAmountRightAsync(MemberAmountRight right, CancellationToken ct = default)
        => await _dbContext.MemberAmountRights.AddAsync(right, ct);

    public async Task AddMemberAmountRightLogAsync(MemberAmountRightLog log, CancellationToken ct = default)
        => await _dbContext.MemberAmountRightLogs.AddAsync(log, ct);

    public Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsAsync(long rightId, CancellationToken ct = default)
        => _dbContext.MemberAmountRightLogs.AsNoTracking().Where(x => x.RightId == rightId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberAmountRightLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<MemberAmountPickup?> FindMemberAmountPickupByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberAmountPickups.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberAmountPickup?> FindMemberAmountPickupByNoAsync(string pickupNo, CancellationToken ct = default)
        => _dbContext.MemberAmountPickups.AsNoTracking().FirstOrDefaultAsync(x => x.PickupNo == pickupNo, ct);

    public Task<List<MemberAmountPickup>> ListMemberAmountPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default)
    {
        var prefix = pickupNo + "-";
        return _dbContext.MemberAmountPickups.AsNoTracking()
            .Where(x => x.PickupNo == pickupNo || x.PickupNo.StartsWith(prefix))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<List<MemberAmountPickup>> ListMemberAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => rightId.HasValue
            ? _dbContext.MemberAmountPickups.AsNoTracking().Where(x => x.RightId == rightId.Value).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct)
            : _dbContext.MemberAmountPickups.AsNoTracking().OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public async Task AddMemberAmountPickupAsync(MemberAmountPickup pickup, CancellationToken ct = default)
        => await _dbContext.MemberAmountPickups.AddAsync(pickup, ct);

    public Task<MemberTargetPlan?> FindMemberTargetPlanByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberTargetPlans.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<List<MemberTargetPlan>> ListActiveMemberTargetPlansByMemberAndBrandsAsync(long memberId, IReadOnlyCollection<long> brandIds, CancellationToken ct = default)
        => brandIds.Count == 0
            ? Task.FromResult(new List<MemberTargetPlan>())
            : _dbContext.MemberTargetPlans
                .Where(x => x.MemberId == memberId && x.Status == MemberTargetPlan.StatusActive && brandIds.Contains(x.BrandId))
                .OrderBy(x => x.Id)
                .ToListAsync(ct);

    public async Task AddMemberTargetPlanAsync(MemberTargetPlan plan, CancellationToken ct = default)
        => await _dbContext.MemberTargetPlans.AddAsync(plan, ct);

    public async Task AddMemberTargetProgressLogAsync(MemberTargetProgressLog log, CancellationToken ct = default)
        => await _dbContext.MemberTargetProgressLogs.AddAsync(log, ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsAsync(long planId, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.PlanId == planId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByRefOrderNoAsync(string refOrderNo, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.RefOrderNo == refOrderNo).OrderBy(x => x.Id).ToListAsync(ct);

    public Task<bool> ExistsMemberTargetProgressLogByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().AnyAsync(x => x.RequestNo == requestNo, ct);

}