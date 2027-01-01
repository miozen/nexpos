using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Pos;

/// <summary>
/// 订单退款用例：1:1 复刻旧版 OmsOrderRefundServiceImpl + RefundStateGuard。
/// 整单退/部分退；退款幂等防重拒绝（POS_REFUND_REPEAT，不回放成功）；
/// D-03 保留：部分退升级整单退仅改状态不清零金额；D-027 #5 退款原因字段落库。
/// </summary>
public sealed class OrderRefundService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<OrderRefundService> _logger;

    public OrderRefundService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<OrderRefundService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderReturn);
        var operatorName = _currentUser.Current?.Username ?? "System";
        var reqId = string.IsNullOrWhiteSpace(request.RequestNo)
            ? throw new BusinessException(BizErrorCode.ValidationFailed, "退款请求号不能为空。")
            : request.RequestNo.Trim();
        var bizType = request.FullRefund ? RefundIdempotent.BizFullRefund : RefundIdempotent.BizPartialRefund;

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                // 幂等防重：先插幂等键，冲突即拒绝（不回放成功）
                var inserted = await session.TryInsertRefundIdempotentAsync(
                    RefundIdempotent.Create(reqId, bizType, DateTime.UtcNow), token);
                if (!inserted)
                {
                    throw new BusinessException(BizErrorCode.RefundRepeat, "退款请求重复，已拒绝。");
                }

                var order = await session.FindSalesOrderByNoAsync(request.OrderNo, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "订单不存在。");
                if (!order.CanRefund())
                {
                    throw new BusinessException(BizErrorCode.RefundStatusInvalid, "订单当前状态不允许退款。");
                }

                var nowUtc = DateTime.UtcNow;
                var details = await session.ListSalesOrderItemsByNoAsync(request.OrderNo, token);
                var refundAmount = request.FullRefund
                    ? await ApplyFullRefundAsync(session, order, details, operatorName, nowUtc, token)
                    : await ApplyPartialRefundAsync(session, order, details, request, operatorName, nowUtc, token);

                // D-027 #5 / L-14：仅当显式提供退款原因时覆盖，避免后续无原因退货清空既有原因
                if (!string.IsNullOrWhiteSpace(request.RefundReason))
                {
                    order.SetRefundReason(request.RefundReason);
                }

                // 1:1 复刻 V1.0.14 MemberTargetBenefitService.markRefundReviewRequired：
                // 计入过升级计划的订单发生整单或部分退款时，写入 REFUND_REVIEW_REQUIRED 复核审计，不自动降级会员等级。
                await MarkTargetRefundReviewRequiredAsync(session, order.OrderNo, reqId, operatorName, nowUtc, token);

                // 退款审计日志（保留中文不转义，并附带退货明细摘要；L-14：超长时缩短字段重新序列化，确保合法 JSON）
                string? itemsSummary = null;
                if (!request.FullRefund && request.Lines is { Count: > 0 })
                {
                    var detailMap = details.ToDictionary(x => x.Id);
                    itemsSummary = string.Join("、", request.Lines
                        .Where(l => l.ReturnQty > 0m && detailMap.ContainsKey(l.DetailId))
                        .Select(l => $"{detailMap[l.DetailId].GoodsName} ×{l.ReturnQty:0.###}"));
                    if (itemsSummary.Length > 1200)
                    {
                        itemsSummary = itemsSummary[..1200] + "...";
                    }
                }

                var logSerializerOptions = new global::System.Text.Json.JsonSerializerOptions
                {
                    Encoder = global::System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                };
                var reasonForLog = request.RefundReason is { Length: > 300 } r ? r[..300] : request.RefundReason;
                string SerializeRefundLog(string? itemsText, string? reasonText) =>
                    global::System.Text.Json.JsonSerializer.Serialize(new
                    {
                        action = request.FullRefund ? "FULL_REFUND" : "PARTIAL_REFUND",
                        orderNo = order.OrderNo,
                        reqId,
                        refundAmount = PosMath.RoundHalfUp(refundAmount),
                        items = itemsText,
                        reason = reasonText
                    }, logSerializerOptions);

                var logJson = SerializeRefundLog(itemsSummary, reasonForLog);
                if (logJson.Length > 2000 && itemsSummary is { Length: > 200 })
                {
                    logJson = SerializeRefundLog(itemsSummary[..200] + "...", reasonForLog);
                }
                if (logJson.Length > 2000)
                {
                    logJson = SerializeRefundLog(null, reasonForLog is { Length: > 100 } sr ? sr[..100] + "..." : reasonForLog);
                }
                await session.AddOrderLogAsync(OrderLog.Create(order.Id, logJson, operatorName, nowUtc), token);

                if (order.MemberId > 0)
                {
                    var syncMember = await ResolveEffectiveMemberAsync(session, order.MemberId, token);
                    await session.MarkCloudSyncOutboxAsync(syncMember?.Id ?? order.MemberId, CloudMemberSyncOutbox.OpUpsert, nowUtc, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                _logger.LogInformation("退款成功 OrderNo={OrderNo} BizType={BizType} Amount={Amount}",
                    order.OrderNo, bizType, refundAmount);
                return new RefundResult(order.OrderNo, order.Status, refundAmount, bizType, Replayed: false);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private async Task<decimal> ApplyFullRefundAsync(
        IPersistenceSession session, SalesOrder order, List<SalesOrderItem> details,
        string operatorName, DateTime utcNow, CancellationToken ct)
    {
        var refundAmount = CalculateFullRefundAmount(order);
        var returnLines = details
            .Select(d => (Detail: d, ReturnQty: d.Quantity - d.ReturnQuantity))
            .Where(x => x.ReturnQty > 0m)
            .ToList();

        // DEF-028: QDP 商品寄存单结算时未扣实体库存，退款禁止回补实体库存，改为校验未提货并原子作废寄存权益
        var isDeferredQuantityOrder = order.OrderNo.StartsWith("QDP", StringComparison.OrdinalIgnoreCase);
        if (isDeferredQuantityOrder)
        {
            await RevokeDeferredQuantityRightsAsync(session, order.OrderNo, operatorName, utcNow, ct);
            foreach (var (detail, returnQty) in returnLines)
            {
                detail.AddReturn(returnQty);
            }
        }
        else if (returnLines.Count > 0)
        {
            await RestoreRefundInventoryAsync(session, order.OrderNo, returnLines, operatorName, utcNow, ct);
        }

        await RestoreFullOrderAssetsAsync(session, order, operatorName, utcNow, ct);
        order.ApplyFullRefund(utcNow);
        return refundAmount;
    }

    private static async Task RevokeDeferredQuantityRightsAsync(
        IPersistenceSession session, string orderNo, string operatorName, DateTime utcNow, CancellationToken ct)
    {
        var prefix = $"{orderNo}-RIGHT-";
        var allRights = await session.ListMemberQuantityRightsAsync(ct);
        var orderRights = allRights
            .Where(r => !string.IsNullOrWhiteSpace(r.RequestNo) &&
                        r.RequestNo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var right in orderRights)
        {
            if (right.RemainingQty < right.TotalQty)
            {
                throw new BusinessException(BizErrorCode.StateConflict, $"商品寄存单「{orderNo}」关联的寄存项【{right.TierName}】已发生提货，不可整单退款。");
            }
        }

        foreach (var right in orderRights)
        {
            var tracked = await session.FindMemberQuantityRightByIdAsync(right.Id, ct);
            if (tracked is null || tracked.Status == MemberQuantityRight.StatusCancelled)
            {
                continue;
            }

            tracked.Cancel($"寄存订单 {orderNo} 整单退款作废", utcNow);
            await session.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                tracked.Id, tracked.MemberId, "CANCEL", -tracked.TotalQty, 0m,
                orderNo, operatorName, $"寄存订单 {orderNo} 整单退款作废", utcNow), ct);
        }
    }

    /// <summary>
    /// 部分退：按明细成交价推演金额，unitCoupon = detail.coupon/qty（4 位 HALF_UP）；
    /// 回补对应库存（含套餐子品与 TH 单据/流水）；applyPartialRefund；检查升级整单退（D-03 不清零金额）。
    /// </summary>
    private async Task<decimal> ApplyPartialRefundAsync(
        IPersistenceSession session, SalesOrder order, List<SalesOrderItem> details,
        RefundRequest request, string operatorName, DateTime utcNow, CancellationToken ct)
    {
        // DEF-028: QDP 寄存单不支持部分退货（须整单作废未提寄存权益）
        if (order.OrderNo.StartsWith("QDP", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(BizErrorCode.StateConflict, "商品寄存单不支持部分退货，请使用整单退款。");
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.RefundQtyInvalid, "部分退必须提供退货明细。");
        }

        decimal refundAmount = 0m;
        decimal costDelta = 0m;
        decimal couponDelta = 0m;
        var returnLines = new List<(SalesOrderItem Detail, decimal ReturnQty)>(request.Lines.Count);
        var plannedReturnByDetail = new Dictionary<long, decimal>();

        foreach (var line in request.Lines)
        {
            var detail = details.FirstOrDefault(x => x.Id == line.DetailId)
                ?? throw new BusinessException(BizErrorCode.RefundNotFound, "退货明细不属于该订单。");
            // L-11: 退货数量统一按 QuantityScale(3) 四舍五入后再校验与回库
            var normalizedQty = PosMath.RoundHalfUp(line.ReturnQty, PosMath.QuantityScale);
            var alreadyPlanned = plannedReturnByDetail.GetValueOrDefault(detail.Id);
            if (normalizedQty <= 0m || normalizedQty + alreadyPlanned > detail.RemainingReturnable)
            {
                throw new BusinessException(BizErrorCode.RefundQtyInvalid, "退货数量无效。");
            }
            plannedReturnByDetail[detail.Id] = alreadyPlanned + normalizedQty;

            // 免券单强制归零（对应 OmsOrderRefundServiceImpl.returnGoods:100-102）
            var totalDetailCoupon = order.CouponAmount <= 0m ? 0m : detail.Coupon;
            var unitCoupon = detail.Quantity > 0m && totalDetailCoupon > 0m
                ? PosMath.RoundHalfUp(totalDetailCoupon / detail.Quantity, 4)
                : 0m;
            // DEF-027: 对齐旧版 OmsOrderRefundServiceImpl.returnGoods:107，GoodsPrice 已是扣券后会员实付单价，禁止再减 unitCoupon
            refundAmount += PosMath.RoundHalfUp(detail.GoodsPrice * normalizedQty);
            costDelta += PosMath.RoundHalfUp(detail.PurchasePrice * normalizedQty);
            couponDelta += PosMath.RoundHalfUp(unitCoupon * normalizedQty);

            returnLines.Add((detail, normalizedQty));
        }

        // L-09: 若本次部分退货将把订单全部退完，且该单含余额支付或满减券，则拦截并提示改用整单退款，避免资产锁死
        var willReturnAll = details.All(d => d.ReturnQuantity + plannedReturnByDetail.GetValueOrDefault(d.Id) >= d.Quantity);
        if (willReturnAll)
        {
            var pays = await session.ListSalesOrderPaysByNoAsync(order.OrderNo, ct);
            var hasBalancePay = pays.Any(p => string.Equals(p.PayMethodCode, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase) && p.NetAmount > 0m);
            if (hasBalancePay || order.UseVoucherAmount > 0m)
            {
                throw new BusinessException(BizErrorCode.StateConflict, "该单含余额支付或满减券且即将全部退完，请直接使用整单退款以原路退还余额与满减券。");
            }
        }

        // L-02: 封顶退回金额与退回券额，严禁退超当前订单剩余可退实付额 FinalSalesAmount 与剩余券额 CouponAmount
        refundAmount = PosMath.RoundHalfUp(Math.Min(refundAmount, Math.Max(0m, order.FinalSalesAmount)));
        couponDelta = PosMath.RoundHalfUp(Math.Min(couponDelta, Math.Max(0m, order.CouponAmount)));

        await RestoreRefundInventoryAsync(session, order.OrderNo, returnLines, operatorName, utcNow, ct);

        order.ApplyPartialRefund(refundAmount, costDelta, couponAmountDelta: couponDelta, couponDeductDelta: couponDelta, utcNow);

        // D-03：部分退升级整单退（仅改状态，不清零优惠字段）
        if (details.All(x => x.ReturnQuantity >= x.Quantity))
        {
            order.UpgradeToFullRefundKeepAmount(utcNow);
        }

        // 部分退仅回补 ConsumeAmount 与单品会员券，不加 CancelTimes、不退满减券、不退余额（1:1 复刻 RefundAssetHelper.processPartialReturnAsset）
        await RestorePartialReturnAssetsAsync(session, order, refundAmount, couponDelta, operatorName, utcNow, ct);
        return refundAmount;
    }

    private static decimal CalculateFullRefundAmount(SalesOrder order)
        => PosMath.RoundHalfUp(order.FinalSalesAmount);

    private static async Task RestoreRefundInventoryAsync(
        IPersistenceSession session,
        string orderNo,
        IReadOnlyList<(SalesOrderItem Detail, decimal ReturnQty)> lines,
        string operatorName,
        DateTime utcNow,
        CancellationToken ct)
    {
        var goodsIds = lines.Select(x => x.Detail.GoodsId).Distinct().ToList();
        var products = (await session.FindProductsByIdsAsync(goodsIds, ct)).ToDictionary(x => x.Id);

        var comboGoodsIds = products.Values.Where(x => x.IsCombo).Select(x => x.Id).ToList();
        var comboMap = (await session.ListCombosByGoodsIdsAsync(comboGoodsIds, ct))
            .GroupBy(x => x.ComboGoodsId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var localNow = DateTime.Now;
        var thSeq = await session.NextDocumentSequenceAsync(
            InventoryDoc.PrefixFor(InventoryDoc.TypeReturn), localNow.ToString("yyyyMMdd"), utcNow, ct);
        var docNo = DocumentSequence.ComposeOrderNo(InventoryDoc.PrefixFor(InventoryDoc.TypeReturn), localNow, thSeq);
        var doc = InventoryDoc.Create(docNo, InventoryDoc.TypeReturn, operatorName, null, utcNow);
        decimal totalCost = 0m;
        int totalQty = 0;

        foreach (var (detail, returnQty) in lines)
        {
            if (!products.TryGetValue(detail.GoodsId, out var goods))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"goods not found: {detail.GoodsId}");
            }

            if (goods.IsCombo)
            {
                var comboRows = await session.AddStockAtomicallyAsync(goods.Id, returnQty, ct);
                if (comboRows == 0)
                {
                    throw new BusinessException(BizErrorCode.RefundQtyInvalid, "退货回库失败。");
                }

                var latestCombo = (await session.FindProductsByIdsAsync([goods.Id], ct)).FirstOrDefault();
                var latestComboStock = latestCombo is not null ? (int)latestCombo.Stock : 0;
                var comboIntQty = (int)returnQty;
                totalQty += comboIntQty;

                await session.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, InventoryDoc.TypeReturn,
                    returnQty, latestComboStock, orderNo, "售后退货回补套餐配额", operatorName, 0m, 0m, utcNow), ct);
                await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, goods.Id, goods.Name, goods.Barcode,
                    comboIntQty, 0m, latestComboStock - comboIntQty, latestComboStock, utcNow), ct);

                if (comboMap.TryGetValue(goods.Id, out var combos))
                {
                    var subIds = combos.Select(x => x.SubGoodsId).Distinct().ToList();
                    var subBeforeMap = (await session.FindProductsByIdsAsync(subIds, ct)).ToDictionary(x => x.Id);
                    foreach (var combo in combos)
                    {
                        if (!subBeforeMap.ContainsKey(combo.SubGoodsId))
                        {
                            continue;
                        }

                        var subQty = PosMath.RoundHalfUp(returnQty * combo.SubGoodsQty, PosMath.QuantityScale);
                        await session.AddStockAtomicallyAsync(combo.SubGoodsId, subQty, ct);
                        var latestSub = (await session.FindProductsByIdsAsync([combo.SubGoodsId], ct)).FirstOrDefault();
                        if (latestSub is null)
                        {
                            continue;
                        }

                        var latestSubStock = (int)latestSub.Stock;
                        var subIntQty = (int)subQty;
                        var cost = latestSub.AvgCostPrice > 0m ? latestSub.AvgCostPrice : latestSub.PurchasePrice;
                        // L-05: 精确按小数数量计算回库成本影响额，禁止对小数退货量 (int) 截断导致成本失真
                        var impact = PosMath.RoundHalfUp(cost * subQty);
                        totalCost += impact;
                        totalQty += subIntQty;

                        await session.AddStockLogAsync(StockLog.Create(
                            latestSub.Id, latestSub.Name, latestSub.Barcode, InventoryDoc.TypeReturn,
                            subQty, latestSubStock, orderNo, "售后退货回补套餐子品库存", operatorName, cost, impact, utcNow), ct);
                        await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                            docNo, latestSub.Id, latestSub.Name, latestSub.Barcode,
                            subIntQty, cost, latestSubStock - subIntQty, latestSubStock, utcNow), ct);
                    }
                }
            }
            else
            {
                var affected = await session.AddStockAtomicallyAsync(detail.GoodsId, returnQty, ct);
                if (affected == 0)
                {
                    throw new BusinessException(BizErrorCode.RefundQtyInvalid, "退货回库失败。");
                }

                var latestGoods = (await session.FindProductsByIdsAsync([detail.GoodsId], ct)).FirstOrDefault();
                var latestStock = latestGoods is not null ? (int)latestGoods.Stock : 0;
                var intQty = (int)returnQty;
                var cost = detail.PurchasePrice;
                // L-05: 精确按小数数量计算回库成本影响额，防止 0.5kg 等称重商品退货成本归零
                var impact = PosMath.RoundHalfUp(cost * returnQty);
                totalCost += impact;
                totalQty += intQty;

                await session.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, InventoryDoc.TypeReturn,
                    returnQty, latestStock, orderNo, "售后退货回补库存", operatorName, cost, impact, utcNow), ct);
                await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, goods.Id, goods.Name, goods.Barcode,
                    intQty, cost, latestStock - intQty, latestStock, utcNow), ct);
            }

            // DEF-032: 退货同步扣减商品累计销量
            var salesDec = (long)Math.Truncate(returnQty);
            if (salesDec > 0)
            {
                await session.AdjustProductSalesAtomicallyAsync(detail.GoodsId, -salesDec, ct);
            }

            detail.AddReturn(returnQty);
        }

        doc.SetTotals(totalQty, totalCost, utcNow);
        await session.AddInventoryDocAsync(doc, ct);
    }

    /// <summary>STAB-19: 若原订单会员已被合并，自动顺着 MergedToMemberId 追踪至存活目标会员，防止退款落入已删幽灵账号。</summary>
    private static async Task<MemberProfile?> ResolveEffectiveMemberAsync(
        IPersistenceSession session, long memberId, CancellationToken ct)
    {
        var current = await session.FindMemberByIdAsync(memberId, ct);
        var visited = new HashSet<long> { memberId };
        for (var hop = 0; hop < 5 && current is { Deleted: true, MergedToMemberId: > 0 }; hop++)
        {
            var nextId = current.MergedToMemberId.Value;
            if (!visited.Add(nextId))
            {
                break;
            }

            var next = await session.FindMemberByIdAsync(nextId, ct);
            if (next is null)
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static async Task RestoreFullOrderAssetsAsync(
        IPersistenceSession session, SalesOrder order, string operatorName, DateTime utcNow, CancellationToken ct)
    {
        if (order.MemberId <= 0)
        {
            return;
        }

        var member = await ResolveEffectiveMemberAsync(session, order.MemberId, ct);
        var targetMemberId = member?.Id ?? order.MemberId;
        await session.RestoreMemberAssetAtomicallyAsync(
            targetMemberId, order.FinalSalesAmount, order.CouponAmount, increaseCancelTimes: true, utcNow, ct);

        if (order.CouponAmount > 0m && member is not null)
        {
            await session.AddMemberLogAsync(MemberLog.Create(
                targetMemberId, member.Name, member.Phone, "COUPON", "REFUND",
                order.CouponAmount, member.Coupon + order.CouponAmount,
                "售后退货返还会员券", operatorName, utcNow, order.OrderNo, 0m), ct);
        }

        // 满减券回补：仅当 use_voucher_amount > 0 时按 order_no 精确还原原券为 UNUSED（原单记录在 order.MemberId 上）
        if (order.UseVoucherAmount > 0m)
        {
            var restoredCount = await session.RestoreMemberCouponsForOrderAsync(order.MemberId, order.OrderNo, ct);
            if (restoredCount > 0 && targetMemberId != order.MemberId)
            {
                await session.TransferUnusedMemberCouponsAsync(order.MemberId, targetMemberId, ct);
            }
            if (restoredCount > 0 && member is not null)
            {
                var unused = await session.CountUnusedMemberCouponsAsync(targetMemberId, ct);
                await session.AddMemberLogAsync(MemberLog.Create(
                    targetMemberId, member.Name, member.Phone, "VOUCHER", "REFUND",
                    restoredCount, unused, "整单退款:退回满减券", operatorName, utcNow, order.OrderNo, null), ct);
            }
        }

        // 余额支付回补（DEF-028：以订单剩余可退 FinalSalesAmount 封顶，防止部分退后再整单退超退余额）
        var pays = await session.ListSalesOrderPaysByNoAsync(order.OrderNo, ct);
        var rawBalancePaid = pays.Where(x => x.PayMethodCode == PaymentMethod.Balance).Sum(x => x.NetAmount);
        var balanceRefund = PosMath.RoundHalfUp(Math.Min(rawBalancePaid, Math.Max(0m, order.FinalSalesAmount)));
        if (balanceRefund > 0m)
        {
            await session.AdjustMemberBalanceAtomicallyAsync(targetMemberId, balanceRefund, ct);
            var balanceAfter = await session.GetMemberBalanceAsync(targetMemberId, ct);
            await session.AddMemberTransactionAsync(
                MemberTransaction.Create(targetMemberId, MemberTransaction.TypeRefund, balanceRefund, balanceAfter,
                    order.OrderNo, "订单退款回补", utcNow), ct);
            if (member is not null)
            {
                await session.AddMemberLogAsync(MemberLog.Create(
                    targetMemberId, member.Name, member.Phone, "BALANCE", "REFUND",
                    balanceRefund, balanceAfter, "整单退款:返还余额", operatorName, utcNow, order.OrderNo, 0m), ct);
            }
        }
    }

    private static async Task RestorePartialReturnAssetsAsync(
        IPersistenceSession session, SalesOrder order, decimal refundSales, decimal refundMemberCoupon,
        string operatorName, DateTime utcNow, CancellationToken ct)
    {
        if (order.MemberId <= 0)
        {
            return;
        }

        var member = await ResolveEffectiveMemberAsync(session, order.MemberId, ct);
        var targetMemberId = member?.Id ?? order.MemberId;
        await session.RestoreMemberAssetAtomicallyAsync(
            targetMemberId, refundSales, refundMemberCoupon, increaseCancelTimes: false, utcNow, ct);

        if (refundMemberCoupon > 0m && member is not null)
        {
            await session.AddMemberLogAsync(MemberLog.Create(
                targetMemberId, member.Name, member.Phone, "COUPON", "REFUND",
                refundMemberCoupon, member.Coupon + refundMemberCoupon,
                "售后退货返还会员券", operatorName, utcNow, order.OrderNo, 0m), ct);
        }
    }

    private static async Task MarkTargetRefundReviewRequiredAsync(
        IPersistenceSession session,
        string orderNo,
        string refundReqId,
        string operatorName,
        DateTime utcNow,
        CancellationToken ct)
    {
        var logs = await session.ListMemberTargetProgressLogsByRefOrderNoAsync(orderNo, ct);
        var planIds = logs
            .Where(x => string.Equals(x.Action, MemberTargetProgressLog.ActionSaleContribution, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.PlanId)
            .Distinct()
            .ToList();

        foreach (var planId in planIds)
        {
            var reviewReqNo = $"{refundReqId}-TARGET-{planId}";
            if (await session.ExistsMemberTargetProgressLogByRequestNoAsync(reviewReqNo, ct))
            {
                continue;
            }

            var plan = await session.FindMemberTargetPlanByIdAsync(planId, ct);
            if (plan is null)
            {
                continue;
            }

            await session.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                plan.Id,
                plan.MemberId,
                0m,
                plan.CurrentAmount,
                orderNo,
                operatorName,
                "TARGET关联销售发生退款，需人工复核",
                utcNow,
                MemberTargetProgressLog.ActionRefundReviewRequired,
                reviewReqNo), ct);
        }
    }
}
