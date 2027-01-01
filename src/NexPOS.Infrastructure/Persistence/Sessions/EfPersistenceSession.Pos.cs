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

/// <summary>EfPersistenceSession 分部实现：收银订单、明细、支付、日志、单号序列、退款幂等与会员资金原子扣还。</summary>
internal sealed partial class EfPersistenceSession
{
    // ===== P3 普通收银交易闭环 =====
    public Task<SalesOrder?> FindSalesOrderByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrders.FirstOrDefaultAsync(x => x.OrderNo == orderNo, ct);

    public Task<SalesOrder?> FindSalesOrderByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.SalesOrders.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public Task<List<SalesOrderItem>> ListSalesOrderItemsByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrderItems.Where(x => x.OrderNo == orderNo).ToListAsync(ct);

    public async Task AddSalesOrderAsync(SalesOrder order, CancellationToken ct = default)
        => await _dbContext.SalesOrders.AddAsync(order, ct);

    public async Task AddSalesOrderItemAsync(SalesOrderItem item, CancellationToken ct = default)
        => await _dbContext.SalesOrderItems.AddAsync(item, ct);

    public async Task AddSalesOrderPayAsync(SalesOrderPay pay, CancellationToken ct = default)
        => await _dbContext.SalesOrderPays.AddAsync(pay, ct);

    public Task<List<SalesOrderPay>> ListSalesOrderPaysByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrderPays.Where(x => x.OrderNo == orderNo).ToListAsync(ct);

    public Task<List<SalesOrderPay>> ListSalesOrderPaysAsync(CancellationToken ct = default)
        => _dbContext.SalesOrderPays.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddOrderLogAsync(OrderLog log, CancellationToken ct = default)
        => await _dbContext.OrderLogs.AddAsync(log, ct);

    public Task<List<OrderLog>> ListOrderLogsByOrderIdAsync(long orderId, CancellationToken ct = default)
        => _dbContext.OrderLogs.AsNoTracking()
            .Where(x => x.OrderId == orderId)
            .OrderBy(x => x.CreateTime)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

    public async Task<int> NextDocumentSequenceAsync(string prefix, string businessDate, DateTime utcNow, CancellationToken ct = default)
    {
        // 先尝试原子递增已有序列（CAS：受影响行数 > 0 即成功）
        var updated = await _dbContext.DocumentSequences
            .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.SequenceValue, x => x.SequenceValue + 1)
                .SetProperty(x => x.UpdateTime, utcNow), ct);
        if (updated > 0)
        {
            return await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .Select(x => x.SequenceValue)
                .FirstAsync(ct);
        }

        // 序列不存在：尝试插入 1；并发冲突时分离失败实体并自增重试（唯一键兜底）
        var created = DocumentSequence.Create(prefix, businessDate, 1, utcNow);
        try
        {
            await _dbContext.DocumentSequences.AddAsync(created, ct);
            await _dbContext.SaveChangesAsync(ct);
            return 1;
        }
        catch (DbUpdateException)
        {
            _dbContext.Entry(created).State = EntityState.Detached;
            await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.SequenceValue, x => x.SequenceValue + 1)
                    .SetProperty(x => x.UpdateTime, utcNow), ct);
            var existing = await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .Select(x => x.SequenceValue)
                .FirstAsync(ct);
            return existing;
        }
    }

    public async Task<bool> TryInsertRefundIdempotentAsync(RefundIdempotent idem, CancellationToken ct = default)
    {
        try
        {
            await _dbContext.RefundIdempotents.AddAsync(idem, ct);
            await _dbContext.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // 主键冲突：同一请求重复退款，放弃本次操作。
            _dbContext.Entry(idem).State = EntityState.Detached;
            return false;
        }
    }

    public async Task AddMemberTransactionAsync(MemberTransaction transaction, CancellationToken ct = default)
        => await _dbContext.MemberTransactions.AddAsync(transaction, ct);

    public Task<int> AdjustMemberBalanceAtomicallyAsync(long memberId, decimal delta, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(delta, PosMath.MoneyScale);
        var nowUtc = DateTime.UtcNow;
        var query = _dbContext.Members.Where(x => x.Id == memberId && x.Balance + scaled >= 0m);
        if (scaled < 0m)
        {
            query = query.Where(x => !x.Deleted);
        }
        return query.ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.Balance, x => x.Balance + scaled)
            .SetProperty(x => x.UpdateTime, nowUtc), ct);
    }

    public Task<decimal> GetMemberBalanceAsync(long memberId, CancellationToken ct = default)
        => _dbContext.Members.Where(x => x.Id == memberId).Select(x => x.Balance).FirstOrDefaultAsync(ct);

    public Task<int> ConsumeMemberAssetAtomicallyAsync(long memberId, decimal consumeAmount, decimal couponDeduct, DateTime utcNow, CancellationToken ct = default)
    {
        var safeAmount = PosMath.RoundHalfUp(consumeAmount, PosMath.MoneyScale);
        var safeCoupon = PosMath.RoundHalfUp(couponDeduct, PosMath.MoneyScale);
        var query = _dbContext.Members.Where(x => x.Id == memberId && !x.Deleted);
        if (safeCoupon > 0m)
        {
            query = query.Where(x => x.Coupon >= safeCoupon);
        }

        return query.ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.ConsumeAmount, x => x.ConsumeAmount + safeAmount)
            .SetProperty(x => x.ConsumeTimes, x => x.ConsumeTimes + 1)
            .SetProperty(x => x.Coupon, x => x.Coupon - safeCoupon)
            .SetProperty(x => x.ConsumeCoupon, x => x.ConsumeCoupon + safeCoupon)
            .SetProperty(x => x.LastVisitTime, utcNow)
            .SetProperty(x => x.UpdateTime, utcNow), ct);
    }

    public Task<int> RestoreMemberAssetAtomicallyAsync(long memberId, decimal refundSales, decimal refundCoupon, bool increaseCancelTimes, DateTime utcNow, CancellationToken ct = default)
    {
        var safeAmount = PosMath.RoundHalfUp(refundSales, PosMath.MoneyScale);
        var safeCoupon = PosMath.RoundHalfUp(refundCoupon, PosMath.MoneyScale);
        var cancelDelta = increaseCancelTimes ? 1 : 0;

        // 防止多次部分退或折扣单退货把 ConsumeAmount / ConsumeCoupon 减为负数
        return _dbContext.Members
            .Where(x => x.Id == memberId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ConsumeAmount, x => x.ConsumeAmount > safeAmount ? x.ConsumeAmount - safeAmount : 0m)
                .SetProperty(x => x.Coupon, x => x.Coupon + safeCoupon)
                .SetProperty(x => x.ConsumeCoupon, x => x.ConsumeCoupon > safeCoupon ? x.ConsumeCoupon - safeCoupon : 0m)
                .SetProperty(x => x.CancelTimes, x => x.CancelTimes + cancelDelta)
                .SetProperty(x => x.UpdateTime, utcNow), ct);
    }

    public async Task<int> ConsumeMemberCouponsAsync(long memberId, string orderNo, int count, DateTime utcNow, long? ruleId = null, int validDays = 0, CancellationToken ct = default)
    {
        if (count <= 0)
        {
            return 0;
        }

        // DEF-025 / DEF-023：按选定 ruleId 精准核销（兼容旧调用缺省 ruleId=1），并在 validDays > 0 时过滤过期券
        var effectiveRuleId = ruleId ?? 1L;
        var query = _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.Status == "UNUSED" && x.RuleId == effectiveRuleId);
        if (validDays > 0)
        {
            var cutoff = utcNow.AddDays(-validDays);
            query = query.Where(x => x.GetTime >= cutoff);
        }

        var ids = await query
            .OrderBy(x => x.GetTime).ThenBy(x => x.Id)
            .Take(count)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (ids.Count < count)
        {
            return 0;
        }

        return await _dbContext.MemberCoupons
            .Where(x => ids.Contains(x.Id) && x.Status == "UNUSED")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "USED")
                .SetProperty(x => x.OrderNo, orderNo)
                .SetProperty(x => x.UseTime, utcNow), ct);
    }

    public async Task<int> RestoreMemberCouponsForOrderAsync(long memberId, string orderNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            return 0;
        }

        // 整单退款精确还原该订单核销的满减券（对应旧版 MemberRefundCommandService.restoreVouchers）
        return await _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.OrderNo == orderNo)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "UNUSED")
                .SetProperty(x => x.OrderNo, (string?)null)
                .SetProperty(x => x.UseTime, (DateTime?)null), ct);
    }

    public Task<int> CountUnusedMemberCouponsAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.CountAsync(x => x.MemberId == memberId && x.Status == "UNUSED", ct);

    public Task<List<ProductCombo>> ListCombosByGoodsIdsAsync(IReadOnlyCollection<long> comboGoodsIds, CancellationToken ct = default)
        => comboGoodsIds.Count == 0
            ? Task.FromResult(new List<ProductCombo>())
            : _dbContext.ProductCombos.Where(x => comboGoodsIds.Contains(x.ComboGoodsId)).ToListAsync(ct);

    public Task<List<Product>> FindProductsByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => ids.Count == 0
            ? Task.FromResult(new List<Product>())
            : _dbContext.Products.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);

}