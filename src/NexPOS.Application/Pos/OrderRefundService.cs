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

                // D-027 #5：退款原因落库
                order.SetRefundReason(request.RefundReason);

                // 1:1 复刻 V1.0.14 MemberTargetBenefitService.markRefundReviewRequired：
                // 计入过升级计划的订单发生整单或部分退款时，写入 REFUND_REVIEW_REQUIRED 复核审计，不自动降级会员等级。
                await MarkTargetRefundReviewRequiredAsync(session, order.OrderNo, reqId, operatorName, nowUtc, token);

                // 退款审计日志
                var logJson = global::System.Text.Json.JsonSerializer.Serialize(new
                {
                    action = request.FullRefund ? "FULL_REFUND" : "PARTIAL_REFUND",
                    orderNo = order.OrderNo,
                    reqId,
                    refundAmount,
                    reason = request.RefundReason
                });
                await session.AddOrderLogAsync(OrderLog.Create(order.Id, logJson, operatorName, nowUtc), token);

                if (order.MemberId > 0)
                {
                    await session.MarkCloudSyncOutboxAsync(order.MemberId, CloudMemberSyncOutbox.OpUpsert, nowUtc, token);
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

        if (returnLines.Count > 0)
        {
            await RestoreRefundInventoryAsync(session, order.OrderNo, returnLines, operatorName, utcNow, ct);
        }

        await RestoreFullOrderAssetsAsync(session, order, operatorName, utcNow, ct);
        order.ApplyFullRefund(utcNow);
        return refundAmount;
    }

    /// <summary>
    /// 部分退：按明细成交价推演金额，unitCoupon = detail.coupon/qty（4 位 HALF_UP）；
    /// 回补对应库存（含套餐子品与 TH 单据/流水）；applyPartialRefund；检查升级整单退（D-03 不清零金额）。
    /// </summary>
    private async Task<decimal> ApplyPartialRefundAsync(
        IPersistenceSession session, SalesOrder order, List<SalesOrderItem> details,
        RefundRequest request, string operatorName, DateTime utcNow, CancellationToken ct)
    {
        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.RefundQtyInvalid, "部分退必须提供退货明细。");
        }

        decimal refundAmount = 0m;
        decimal costDelta = 0m;
        decimal couponDelta = 0m;
        var returnLines = new List<(SalesOrderItem Detail, decimal ReturnQty)>(request.Lines.Count);

        foreach (var line in request.Lines)
        {
            var detail = details.FirstOrDefault(x => x.Id == line.DetailId)
                ?? throw new BusinessException(BizErrorCode.RefundNotFound, "退货明细不属于该订单。");
            if (line.ReturnQty <= 0m || line.ReturnQty > detail.RemainingReturnable)
            {
                throw new BusinessException(BizErrorCode.RefundQtyInvalid, "退货数量无效。");
            }

            // 免券单强制归零（对应 OmsOrderRefundServiceImpl.returnGoods:100-102）
            var totalDetailCoupon = order.CouponAmount <= 0m ? 0m : detail.Coupon;
            var unitCoupon = detail.Quantity > 0m && totalDetailCoupon > 0m
                ? PosMath.RoundHalfUp(totalDetailCoupon / detail.Quantity, 4)
                : 0m;
            refundAmount += PosMath.RoundHalfUp((detail.GoodsPrice - unitCoupon) * line.ReturnQty);
            costDelta += PosMath.RoundHalfUp(detail.PurchasePrice * line.ReturnQty);
            couponDelta += PosMath.RoundHalfUp(unitCoupon * line.ReturnQty);

            returnLines.Add((detail, line.ReturnQty));
        }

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

        var docNo = $"{InventoryDoc.PrefixFor(InventoryDoc.TypeReturn)}{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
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
                    returnQty, latestComboStock, orderNo, "refund combo allocation", operatorName, 0m, 0m, utcNow), ct);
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
                        var impact = PosMath.RoundHalfUp(cost * subIntQty);
                        totalCost += impact;
                        totalQty += subIntQty;

                        await session.AddStockLogAsync(StockLog.Create(
                            latestSub.Id, latestSub.Name, latestSub.Barcode, InventoryDoc.TypeReturn,
                            subQty, latestSubStock, orderNo, "refund combo physical stock", operatorName, cost, impact, utcNow), ct);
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
                var impact = PosMath.RoundHalfUp(cost * intQty);
                totalCost += impact;
                totalQty += intQty;

                await session.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, InventoryDoc.TypeReturn,
                    returnQty, latestStock, orderNo, "refund goods stock", operatorName, cost, impact, utcNow), ct);
                await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, goods.Id, goods.Name, goods.Barcode,
                    intQty, cost, latestStock - intQty, latestStock, utcNow), ct);
            }

            detail.AddReturn(returnQty);
        }

        doc.SetTotals(totalQty, totalCost, utcNow);
        await session.AddInventoryDocAsync(doc, ct);
    }

    private static async Task RestoreFullOrderAssetsAsync(
        IPersistenceSession session, SalesOrder order, string operatorName, DateTime utcNow, CancellationToken ct)
    {
        if (order.MemberId <= 0)
        {
            return;
        }

        var member = await session.FindMemberByIdAsync(order.MemberId, ct);
        await session.RestoreMemberAssetAtomicallyAsync(
            order.MemberId, order.FinalSalesAmount, order.CouponAmount, increaseCancelTimes: true, utcNow, ct);

        if (order.CouponAmount > 0m && member is not null)
        {
            await session.AddMemberLogAsync(MemberLog.Create(
                order.MemberId, member.Name, member.Phone, "COUPON", "REFUND",
                order.CouponAmount, member.Coupon + order.CouponAmount,
                "售后退货返还会员券", operatorName, utcNow, order.OrderNo, 0m), ct);
        }

        // 满减券回补：仅当 use_voucher_amount > 0 时按 order_no 精确还原原券为 UNUSED
        if (order.UseVoucherAmount > 0m)
        {
            var restoredCount = await session.RestoreMemberCouponsForOrderAsync(order.MemberId, order.OrderNo, ct);
            if (restoredCount > 0 && member is not null)
            {
                var unused = await session.CountUnusedMemberCouponsAsync(order.MemberId, ct);
                await session.AddMemberLogAsync(MemberLog.Create(
                    order.MemberId, member.Name, member.Phone, "VOUCHER", "REFUND",
                    restoredCount, unused, "整单退款:退回满减券", operatorName, utcNow, order.OrderNo, null), ct);
            }
        }

        // 余额支付回补（订单实付中 BALANCE 部分）
        var pays = await session.ListSalesOrderPaysByNoAsync(order.OrderNo, ct);
        var balanceRefund = pays.Where(x => x.PayMethodCode == PaymentMethod.Balance).Sum(x => x.NetAmount);
        if (balanceRefund > 0m)
        {
            await session.AdjustMemberBalanceAtomicallyAsync(order.MemberId, balanceRefund, ct);
            var balanceAfter = await session.GetMemberBalanceAsync(order.MemberId, ct);
            await session.AddMemberTransactionAsync(
                MemberTransaction.Create(order.MemberId, MemberTransaction.TypeRefund, balanceRefund, balanceAfter,
                    order.OrderNo, "订单退款回补", utcNow), ct);
            if (member is not null)
            {
                await session.AddMemberLogAsync(MemberLog.Create(
                    order.MemberId, member.Name, member.Phone, "BALANCE", "REFUND",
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

        var member = await session.FindMemberByIdAsync(order.MemberId, ct);
        await session.RestoreMemberAssetAtomicallyAsync(
            order.MemberId, refundSales, refundMemberCoupon, increaseCancelTimes: false, utcNow, ct);

        if (refundMemberCoupon > 0m && member is not null)
        {
            await session.AddMemberLogAsync(MemberLog.Create(
                order.MemberId, member.Name, member.Phone, "COUPON", "REFUND",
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
