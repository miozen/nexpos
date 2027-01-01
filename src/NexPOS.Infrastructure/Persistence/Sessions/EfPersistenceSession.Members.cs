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

/// <summary>EfPersistenceSession 分部实现：会员档案、品牌等级、资产流水与合并审计。</summary>
internal sealed partial class EfPersistenceSession
{
    // ---- P2.4 会员档案 ----

    public Task<List<MemberProfile>> ListMembersAsync(CancellationToken ct = default)
        => _dbContext.Members.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberProfile>> FindMembersByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => _dbContext.Members.Where(x => ids.Contains(x.Id)).ToListAsync(ct);

    public Task<MemberProfile?> FindMemberByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberProfile?> FindMemberByCodeAsync(string code, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Code == code.Trim(), ct);

    public Task<MemberProfile?> FindMemberByPhoneAsync(string phone, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Phone == phone.Trim(), ct);

    public async Task AddMemberAsync(MemberProfile member, CancellationToken ct = default)
        => await _dbContext.Members.AddAsync(member, ct);

    public Task<List<MemberBrandLevel>> ListMemberBrandLevelsAsync(CancellationToken ct = default)
        => _dbContext.MemberBrandLevels.AsNoTracking().OrderBy(x => x.MemberId).ThenBy(x => x.Brand).ToListAsync(ct);

    public Task<List<MemberBrandLevel>> ListMemberBrandLevelsByMemberAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberBrandLevels.AsNoTracking().Where(x => x.MemberId == memberId).OrderBy(x => x.Brand).ToListAsync(ct);

    public async Task AddMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
        => await _dbContext.MemberBrandLevels.AddAsync(level, ct);

    public Task UpdateMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
    {
        var local = _dbContext.MemberBrandLevels.Local.FirstOrDefault(x => x.Id == level.Id);
        if (local is not null && !ReferenceEquals(local, level))
        {
            _dbContext.Entry(local).CurrentValues.SetValues(level);
        }
        else
        {
            _dbContext.MemberBrandLevels.Update(level);
        }
        return Task.CompletedTask;
    }

    public Task RemoveMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
    {
        // STAB-15: 同一事务内先新增 SaveChanges 后再经 AsNoTracking 查出删除（如重复手机号批量导入）时，
        // 必须优先移除 ChangeTracker.Local 中已跟踪的同键实例，避免 ThrowIdentityConflict 崩溃！
        var local = _dbContext.MemberBrandLevels.Local.FirstOrDefault(x => x.Id == level.Id);
        _dbContext.MemberBrandLevels.Remove(local ?? level);
        return Task.CompletedTask;
    }

    public Task<List<MemberLog>> ListMemberLogsAsync(CancellationToken ct = default)
        => _dbContext.MemberLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddMemberLogAsync(MemberLog log, CancellationToken ct = default)
        => await _dbContext.MemberLogs.AddAsync(log, ct);

    public Task<List<MemberMerge>> ListMemberMergesAsync(CancellationToken ct = default)
        => _dbContext.MemberMerges.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<MemberMerge?> FindMemberMergeByNoAsync(string mergeNo, CancellationToken ct = default)
        => _dbContext.MemberMerges.FirstOrDefaultAsync(x => x.MergeNo == mergeNo.Trim(), ct);

    public Task<MemberMerge?> FindMemberMergeBySourceAsync(long sourceMemberId, CancellationToken ct = default)
        => _dbContext.MemberMerges.FirstOrDefaultAsync(x => x.SourceMemberId == sourceMemberId, ct);

    public async Task AddMemberMergeAsync(MemberMerge merge, CancellationToken ct = default)
        => await _dbContext.MemberMerges.AddAsync(merge, ct);

    public Task<List<MemberCoupon>> ListMemberCouponsAsync(CancellationToken ct = default)
        => _dbContext.MemberCoupons.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddMemberCouponAsync(MemberCoupon coupon, CancellationToken ct = default)
        => await _dbContext.MemberCoupons.AddAsync(coupon, ct);

    public Task<int> TransferUnusedMemberCouponsAsync(long sourceMemberId, long targetMemberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons
            .Where(x => x.MemberId == sourceMemberId && x.Status == "UNUSED")
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.MemberId, targetMemberId), ct);

    public Task<List<RechargeOrder>> ListRechargeOrdersAsync(CancellationToken ct = default)
        => _dbContext.RechargeOrders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberQuantityRight>> ListMemberQuantityRightsAsync(CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberAmountRight>> ListMemberAmountRightsAsync(CancellationToken ct = default)
        => _dbContext.MemberAmountRights.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberTargetPlan>> ListMemberTargetPlansAsync(CancellationToken ct = default)
        => _dbContext.MemberTargetPlans.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<SalesOrder>> ListSalesOrdersAsync(CancellationToken ct = default)
        => _dbContext.SalesOrders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<SalesOrderItem>> ListSalesOrderItemsAsync(CancellationToken ct = default)
        => _dbContext.SalesOrderItems.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

}