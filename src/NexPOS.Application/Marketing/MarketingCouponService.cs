using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Marketing;

/// <summary>
/// R3.7 营销与满减券规则核心应用服务：
/// 1) 满减券规则 CRUD（强制 D-02 门槛/减免校验与引用删除守卫）；
/// 2) 批量发券召回（BatchIssueVoucherDTO，写 VOUCHER / ISSUE 流水与 source_order_no）；
/// 3) 会员可用满减券卡包聚合（1:1 对齐旧版 getMemberCoupons，供 R3.5 前台收银直接调用）；
/// 4) 营销作战看板（品类占比、Top 50 爆品榜、品类创收排行、单品多日动销趋势）。
/// </summary>
public sealed class MarketingCouponService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _session;

    public MarketingCouponService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession session)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _session = session;
    }

    private string ResolveOperator(string? op) =>
        !string.IsNullOrWhiteSpace(op) ? op.Trim() : (_session.Current?.Username ?? "system");

    private void EnsureAnyPermission(params string[] perms)
    {
        _session.EnsureAuthenticated();

        if (_session.Current!.IsAdmin || perms.Any(_session.HasPermission))
        {
            return;
        }

        throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有执行该操作的权限。");
    }

    // ==================== 1. 满减券规则 CRUD ====================

    public async Task<List<CouponRuleSummaryDto>> ListCouponRulesAsync(string? keyword = null, bool? enabledFilter = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.OrderList, PermissionCatalog.MemberView, PermissionCatalog.PosCashier);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var rules = await db.ListCouponRulesAsync(ct);
        var allCoupons = await db.ListMemberCouponsAsync(ct);

        var unusedMap = allCoupons
            .Where(c => c.Status == "UNUSED")
            .GroupBy(c => c.RuleId)
            .ToDictionary(g => g.Key, g => g.Count());
        var totalMap = allCoupons
            .GroupBy(c => c.RuleId)
            .ToDictionary(g => g.Key, g => g.Count());

        IEnumerable<CouponRule> query = rules;
        if (enabledFilter.HasValue)
        {
            query = query.Where(x => x.Enabled == enabledFilter.Value);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.Remark) && x.Remark.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        return query
            .OrderByDescending(x => x.Enabled)
            .ThenByDescending(x => x.CreateTime)
            .ThenBy(x => x.Id)
            .Select(r => new CouponRuleSummaryDto(
                r.Id, r.Name, r.ThresholdAmount, r.DiscountAmount, r.ValidDays, r.Enabled,
                unusedMap.TryGetValue(r.Id, out var u) ? u : 0,
                totalMap.TryGetValue(r.Id, out var t) ? t : 0,
                r.Remark, r.UpdateTime))
            .ToList();
    }

    public async Task<long> SaveCouponRuleAsync(SaveCouponRuleRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit);
        ArgumentNullException.ThrowIfNull(request);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var now = DateTime.UtcNow;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var entity = await db.FindCouponRuleByIdAsync(request.Id.Value, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的满减券规则。");
                entity.Update(request.Name, request.ThresholdAmount, request.DiscountAmount, request.ValidDays, request.Enabled, request.Remark, now);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
            else
            {
                var entity = CouponRule.Create(request.Name, request.ThresholdAmount, request.DiscountAmount, request.ValidDays, request.Enabled, request.Remark, now);
                await db.AddCouponRuleAsync(entity, token);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
        }, ct);
    }

    /// <summary>删除守卫（用户确认选项 A）：存在关联发券记录时禁止物理删除，提示改用停用。</summary>
    public async Task DeleteCouponRuleAsync(long ruleId, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var entity = await db.FindCouponRuleByIdAsync(ruleId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的满减券规则。");

            var refCount = await db.CountMemberCouponsByRuleAsync(ruleId, token);
            if (refCount > 0)
            {
                throw new BusinessException(
                    BizErrorCode.StateConflict,
                    $"该满减券规则已关联 {refCount} 条会员领券记录，为保护历史账目与会员卡包引用完整，禁止删除；请点击「编辑」将其设为停用。");
            }

            await db.RemoveCouponRuleAsync(entity, token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    // ==================== 2. 批量发券召回 (BatchIssueVoucherDTO) ====================

    public async Task<BatchIssueVoucherResult> BatchIssueVouchersAsync(BatchIssueVoucherRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit);
        ArgumentNullException.ThrowIfNull(request);
        var distinctIds = request.MemberIds?.Where(id => id > 0).Distinct().ToList() ?? [];
        if (distinctIds.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少选择 1 位目标会员。");
        }

        if (request.Quantity <= 0 || request.Quantity > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "单人发放张数必须在 1～50 张之间。");
        }

        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var rule = await db.FindCouponRuleByIdAsync(request.RuleId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "请选择有效的满减券规则。");
                if (!rule.Enabled)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, $"满减券规则【{rule.Name}】已停用，无法发放。");
                }

                var members = await db.FindMembersByIdsAsync(distinctIds, token);
                var activeMembers = members.Where(m => !m.Deleted).ToList();
                if (activeMembers.Count == 0)
                {
                    throw new BusinessException(BizErrorCode.MemberNotFound, "未找到有效的在册会员。");
                }

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var bizDate = localNow.ToString("yyyyMMdd");
                var seq = await db.NextDocumentSequenceAsync("MI", bizDate, now, token);
                var batchNo = NexPOS.Domain.Pos.DocumentSequence.ComposeOrderNo("MI", localNow, seq);

                var totalIssued = 0;
                foreach (var member in activeMembers)
                {
                    for (var i = 0; i < request.Quantity; i++)
                    {
                        await db.AddMemberCouponAsync(MemberCoupon.Create(member.Id, rule.Id, now, batchNo), token);
                    }

                    await db.SaveChangesAsync(token);
                    var afterUnused = await db.CountUnusedMemberCouponsAsync(member.Id, token);

                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "VOUCHER", "ISSUE", request.Quantity, afterUnused,
                        string.IsNullOrWhiteSpace(request.Remark)
                            ? $"营销活动批量发券【{rule.Name}】×{request.Quantity}"
                            : $"{request.Remark.Trim()}（{rule.Name}×{request.Quantity}）",
                        op, now, batchNo, 0m), token);

                    await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                    totalIssued += request.Quantity;
                }

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return new BatchIssueVoucherResult(batchNo, activeMembers.Count, totalIssued);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ==================== 3. 会员可用满减券卡包聚合 (getMemberCoupons) ====================

    public async Task<List<MemberAvailableCouponDto>> GetMemberAvailableCouponsAsync(long memberId, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.PosCashier, PermissionCatalog.MemberView);
        if (memberId <= 0)
        {
            return [];
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var unused = await db.ListUnusedMemberCouponsByMemberAsync(memberId, ct);
        if (unused.Count == 0)
        {
            return [];
        }

        var nowUtc = DateTime.UtcNow;
        var allRules = (await db.ListCouponRulesAsync(ct)).ToDictionary(r => r.Id);
        // DEF-023: 停用规则仅禁新发，已发券在 ValidDays(>0) 有效期内可用、超期过滤
        var validUnused = unused.Where(c =>
        {
            if (!allRules.TryGetValue(c.RuleId, out var r)) return false;
            return r.ValidDays <= 0 || c.GetTime.AddDays(r.ValidDays) >= nowUtc;
        }).ToList();

        var countByRule = validUnused
            .GroupBy(x => x.RuleId)
            .ToDictionary(g => g.Key, g => g.Count());
        var rules = allRules.Values
            .Where(r => countByRule.ContainsKey(r.Id))
            .OrderBy(r => r.ThresholdAmount)
            .ThenByDescending(r => r.DiscountAmount)
            .ToList();

        return rules.Select(r => new MemberAvailableCouponDto(
            r.Id, r.Name, r.ThresholdAmount, r.DiscountAmount, countByRule[r.Id])).ToList();
    }

    // ==================== 4. 营销作战看板（商品结构与爆品排榜） ====================

    public async Task<MarketingBoardDto> GetMarketingBoardAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.OrderList, PermissionCatalog.MemberView);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var products = (await db.ListProductsAsync(ct)).ToDictionary(x => x.Id);
        var categories = (await db.ListProductCategoriesAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        var validOrderNos = orders
            .Where(o => IsEffectiveSalesOrder(o.Status))
            .Where(o =>
            {
                var localDay = o.PaymentTime.ToLocalTime().Date;
                return localDay >= startDay && localDay <= endDay;
            })
            .Select(o => o.OrderNo)
            .ToHashSet(StringComparer.Ordinal);

        var effectiveItems = items
            .Where(i => validOrderNos.Contains(i.OrderNo))
            .Select(i =>
            {
                var netQty = Math.Max(0m, i.Quantity - i.ReturnQuantity);
                // DEF-022: 统一按实际成交单价 GoodsPrice 核算营销看板销售额
                var netAmount = PosMath.RoundHalfUp(i.GoodsPrice * netQty);
                long catId = i.CategoryId ?? (products.TryGetValue(i.GoodsId, out var p) ? p.CategoryId ?? 0L : 0L);
                string catName = !string.IsNullOrWhiteSpace(i.CategoryName)
                    ? i.CategoryName!
                    : (catId > 0 && categories.TryGetValue(catId, out var cn) ? cn : "未分类");
                return (Item: i, NetQty: netQty, NetAmount: netAmount, CategoryId: catId, CategoryName: catName);
            })
            .Where(x => x.NetQty > 0m)
            .ToList();

        var totalNetSales = PosMath.RoundHalfUp(effectiveItems.Sum(x => x.NetAmount));
        var totalNetQty = PosMath.RoundHalfUp(effectiveItems.Sum(x => x.NetQty), PosMath.QuantityScale);

        var catRanks = effectiveItems
            .GroupBy(x => new { x.CategoryId, x.CategoryName })
            .Select(g => new
            {
                g.Key.CategoryId,
                g.Key.CategoryName,
                Qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQty), PosMath.QuantityScale),
                Amount = PosMath.RoundHalfUp(g.Sum(x => x.NetAmount))
            })
            .OrderByDescending(x => x.Amount)
            .ThenByDescending(x => x.Qty)
            .Select((x, idx) => new CategorySalesRankDto(
                idx + 1,
                x.CategoryId,
                x.CategoryName,
                x.Qty,
                x.Amount,
                totalNetSales > 0m ? PosMath.RoundHalfUp(x.Amount / totalNetSales * 100m, 1) : 0m))
            .ToList();

        var topGoods = effectiveItems
            .GroupBy(x => new { x.Item.GoodsId, x.Item.GoodsName, x.Item.GoodsBarcode })
            .Select(g => new
            {
                g.Key.GoodsId,
                g.Key.GoodsName,
                g.Key.GoodsBarcode,
                Qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQty), PosMath.QuantityScale),
                Amount = PosMath.RoundHalfUp(g.Sum(x => x.NetAmount))
            })
            .OrderByDescending(x => x.Qty)
            .ThenByDescending(x => x.Amount)
            .Take(50)
            .Select((x, idx) => new TopGoodsRankDto(idx + 1, x.GoodsId, x.GoodsName, x.GoodsBarcode, x.Qty, x.Amount))
            .ToList();

        return new MarketingBoardDto(
            startDay, endDay, totalNetSales, totalNetQty,
            topGoods.Count, catRanks.Count, catRanks, topGoods);
    }

    public async Task<GoodsTrendResultDto> GetGoodsTrendAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        IReadOnlyList<long> goodsIds,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.OrderList, PermissionCatalog.MemberView);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;
        var targetIds = goodsIds.Where(id => id > 0).Distinct().Take(5).ToList();

        var days = new List<DateTime>();
        for (var d = startDay; d <= endDay; d = d.AddDays(1))
        {
            days.Add(d);
        }

        var labels = days.Select(d => d.ToString("MM-dd")).ToList();
        if (targetIds.Count == 0)
        {
            return new GoodsTrendResultDto(labels, []);
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);

        var orderDayMap = orders
            .Where(o => IsEffectiveSalesOrder(o.Status))
            .Select(o => new { o.OrderNo, Day = o.PaymentTime.ToLocalTime().Date })
            .Where(x => x.Day >= startDay && x.Day <= endDay)
            .ToDictionary(x => x.OrderNo, x => x.Day, StringComparer.Ordinal);

        var filteredItems = items
            .Where(i => targetIds.Contains(i.GoodsId) && orderDayMap.ContainsKey(i.OrderNo))
            .ToList();

        var nameMap = filteredItems
            .GroupBy(i => i.GoodsId)
            .ToDictionary(g => g.Key, g => g.First().GoodsName);

        var series = new List<GoodsTrendSeriesDto>();
        foreach (var gid in targetIds)
        {
            var byDay = filteredItems
                .Where(i => i.GoodsId == gid)
                .GroupBy(i => orderDayMap[i.OrderNo])
                .ToDictionary(
                    g => g.Key,
                    g => (
                        Qty: PosMath.RoundHalfUp(g.Sum(i => Math.Max(0m, i.Quantity - i.ReturnQuantity)), PosMath.QuantityScale),
                        Amt: PosMath.RoundHalfUp(g.Sum(i => i.GoodsPrice * Math.Max(0m, i.Quantity - i.ReturnQuantity)))
                    ));

            var amounts = days.Select(d => byDay.TryGetValue(d, out var v) ? v.Amt : 0m).ToList();
            var qtys = days.Select(d => byDay.TryGetValue(d, out var v) ? v.Qty : 0m).ToList();
            var gName = nameMap.TryGetValue(gid, out var n) ? n : $"商品#{gid}";
            series.Add(new GoodsTrendSeriesDto(gid, gName, amounts, qtys));
        }

        return new GoodsTrendResultDto(labels, series);
    }

    private static bool IsEffectiveSalesOrder(string? status)
    {
        var s = (status ?? string.Empty).Trim().ToUpperInvariant();
        return s is SalesOrder.StatusPaid or SalesOrder.StatusPartialRefunded;
    }
}
