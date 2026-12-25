using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Pos;

/// <summary>
/// 收银台用例：试算 + 结算编排（CheckoutOrchestrator）。
/// 1:1 复刻旧版统一计价与结算流水线；试算与正式结算共用同一计价引擎；
/// 幂等按 request_no 成功回放；D-01 找零在 PaymentNormalizer 单一原子完成；D-02 修复在引擎内。
/// </summary>
public sealed class PosCashierService
{
    private const string OrderPrefix = "REQ";
    private const int DefaultVoucherRuleId = 1;

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<PosCashierService> _logger;

    public PosCashierService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<PosCashierService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// 试算（不落库）：`/pos/trial` 等价。旧版试算只算商品金额与优惠，不要求支付方式；
    /// 支付信息仅在结算弹窗录入（D-028：取消试算按钮，购物车变更自动防抖试算）。
    /// </summary>
    public Task<TrialResult> TrialAsync(TrialRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.PosCashier);
        return ReadAsync(async session => await BuildTrialAsync(session, request, ct, requirePayment: false), ct);
    }

    /// <summary>正式结算：`/pos/settleAccounts` 等价，带幂等成功回放。</summary>
    public Task<CheckoutResult> CheckoutAsync(CheckoutRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.PosCashier);
        var operatorName = _currentUser.Current?.Username ?? "System";
        var requestNo = string.IsNullOrWhiteSpace(request.RequestNo)
            ? throw new BusinessException(BizErrorCode.ValidationFailed, "结算请求号不能为空。")
            : request.RequestNo.Trim();

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            // 幂等闸口：先按 request_no，兼容回退 order_no（旧版 CheckoutOrderService:37-51）
            var existing = await session.FindSalesOrderByRequestNoAsync(requestNo, token)
                ?? await session.FindSalesOrderByNoAsync(requestNo, token);
            if (existing is not null)
            {
                var replayPayments = await session.ListSalesOrderPaysByNoAsync(existing.OrderNo, token);
                return new CheckoutResult(
                    existing.OrderNo, requestNo, existing.Status,
                    new TrialResult(
                        existing.RetailAmount, existing.MemberAmount, existing.PrivilegeAmount, existing.CostAmount,
                        existing.ActualCouponDeduct, existing.WaivedCouponAmount, existing.MemberAmount,
                        existing.UseVoucherAmount, existing.ManualDiscountAmount, existing.PayAmount,
                        replayPayments.Sum(x => x.OriginalAmount),
                        replayPayments.Sum(x => x.ChangeAllocated),
                        replayPayments.Sum(x => x.NetAmount),
                        replayPayments.Select(ToPaymentView).ToList(), []),
                    existing.Id,
                    Replayed: true);
            }

            // 计价 + 支付归一（与试算同一入口；结算强制要求支付方式）
            var trial = await BuildTrialAsync(session, request.Trial, token, requirePayment: true);

            await session.BeginTransactionAsync(token);
            try
            {
                var nowUtc = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var sequence = await session.NextDocumentSequenceAsync(OrderPrefix, localNow.ToString("yyyyMMdd"), nowUtc, token);
                var orderNo = DocumentSequence.ComposeOrderNo(OrderPrefix, localNow, sequence);

                var memberId = request.Trial.MemberId ?? 0L;
                var memberName = string.IsNullOrWhiteSpace(request.MemberName) ? "零售" : request.MemberName.Trim();
                var hasMember = memberId > 0;

                var order = SalesOrder.Create(
                    orderNo, requestNo, memberName, memberId, vip: hasMember, SalesOrder.StatusPaid,
                    trial.TotalCostAmount, trial.TotalRetailAmount, trial.FinalPayAmount,
                    trial.ActualCouponDeduct, trial.FinalPayAmount,
                    trial.VoucherDeduct, trial.ManualDeduct,
                    trial.TotalRetailAmount, trial.TotalMemberAmount, trial.TotalPrivilegeAmount,
                    trial.ActualCouponDeduct, trial.WaivedCouponAmount,
                    request.Remark, nowUtc, operatorName, nowUtc);
                await session.AddSalesOrderAsync(order, token);
                await session.SaveChangesAsync(token); // 取得 order.Id

                // 明细
                foreach (var line in trial.Lines)
                {
                    var cart = request.Trial.Items.First(x => x.GoodsId == line.GoodsId);
                    var item = SalesOrderItem.Create(
                        orderNo, line.GoodsId, cart.BrandId, cart.Barcode, line.GoodsName,
                        line.MemberPrice, line.MemberPrice, 0m, cart.MemberPrice ?? 0m,
                        PosMath.RoundHalfUp(line.CouponAmount * line.Quantity), line.Quantity, cart.CategoryId, cart.CategoryName);
                    await session.AddSalesOrderItemAsync(item, token);
                }

                // 支付流水（D-01：净入账/找零分摊不被覆盖）
                foreach (var p in trial.Payments)
                {
                    var pay = SalesOrderPay.Create(
                        orderNo, p.PayMethodCode, p.PayMethodName, p.PayTag,
                        p.OriginalAmount, p.NetAmount, p.ChangeAllocated, nowUtc);
                    await session.AddSalesOrderPayAsync(pay, token);
                }

                // 扣库存 CAS + 套餐子品联动 + 库存单据与流水（1:1 复刻 GmsStockCommandService.deductStockMutation，D-027 #7）
                await DeductSaleInventoryAsync(session, orderNo, request.Trial.Items, trial.Lines, operatorName, nowUtc, token);

                // 会员资产扣减（消费统计/单品券额/满减券/余额 + MemberLog + MemberTransaction）
                var balancePaid = trial.Payments
                    .Where(x => x.PayMethodCode == PaymentMethod.Balance)
                    .Sum(x => x.NetAmount);
                if (balancePaid > 0m && !hasMember)
                {
                    throw new BusinessException(BizErrorCode.InsufficientBalance, "余额支付必须绑定会员。");
                }

                if (hasMember)
                {
                    var member = await session.FindMemberByIdAsync(memberId, token);
                    if (member is null || member.Deleted)
                    {
                        throw new BusinessException(BizErrorCode.MemberNotFound, "会员不存在或已删除。");
                    }

                    var assetRows = await session.ConsumeMemberAssetAtomicallyAsync(
                        memberId, trial.FinalPayAmount, trial.ActualCouponDeduct, nowUtc, token);
                    if (assetRows == 0)
                    {
                        if (trial.ActualCouponDeduct > 0m)
                        {
                            throw new BusinessException(BizErrorCode.CouponNotEnough, "扣款失败：券余额不足。");
                        }

                        throw new BusinessException(BizErrorCode.MemberNotFound, "会员不存在或已删除。");
                    }

                    if (trial.ActualCouponDeduct > 0m)
                    {
                        await session.AddMemberLogAsync(MemberLog.Create(
                            memberId, member.Name, member.Phone, "COUPON", "CONSUME",
                            -trial.ActualCouponDeduct, member.Coupon - trial.ActualCouponDeduct,
                            "订单自动抵扣会员券", operatorName, nowUtc, orderNo, 0m), token);
                    }

                    // 扣满减券（ruleId=1，按张数，写入 order_no 与 use_time）
                    if (request.Trial.VoucherCount > 0)
                    {
                        var consumed = await session.ConsumeMemberCouponsAsync(
                            memberId, orderNo, request.Trial.VoucherCount, nowUtc, token);
                        if (consumed < request.Trial.VoucherCount)
                        {
                            throw new BusinessException(BizErrorCode.CouponNotEnough, "会员满减券不足。");
                        }

                        var remainingVouchers = await session.CountUnusedMemberCouponsAsync(memberId, token);
                        await session.AddMemberLogAsync(MemberLog.Create(
                            memberId, member.Name, member.Phone, "VOUCHER", "CONSUME",
                            -request.Trial.VoucherCount, remainingVouchers,
                            $"核销满减券 | 规则ID:{DefaultVoucherRuleId} | 张数:{request.Trial.VoucherCount}",
                            operatorName, nowUtc, orderNo, null), token);
                    }

                    // 扣会员余额（BALANCE 支付）并写资金流水与会员日志
                    if (balancePaid > 0m)
                    {
                        var affected = await session.AdjustMemberBalanceAtomicallyAsync(memberId, -balancePaid, token);
                        if (affected == 0)
                        {
                            throw new BusinessException(BizErrorCode.InsufficientBalance, "会员余额不足。");
                        }

                        var balanceAfter = await session.GetMemberBalanceAsync(memberId, token);
                        await session.AddMemberTransactionAsync(
                            MemberTransaction.Create(memberId, MemberTransaction.TypeConsume, balancePaid, balanceAfter,
                                orderNo, "收银余额支付", nowUtc), token);
                        await session.AddMemberLogAsync(MemberLog.Create(
                            memberId, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balanceAfter, "收银台支付扣除", operatorName, nowUtc, orderNo, 0m), token);
                    }
                }

                // 审计日志 SETTLE_SUCCESS（含 payMethods/finalPay/totalPaid/change）
                var payMethods = string.Join(",", trial.Payments.Select(x => x.PayMethodCode).Distinct(StringComparer.OrdinalIgnoreCase));
                var logJson = global::System.Text.Json.JsonSerializer.Serialize(new
                {
                    action = "SETTLE_SUCCESS",
                    orderNo,
                    payMethods,
                    finalPay = trial.FinalPayAmount,
                    totalPaid = trial.TotalPaid,
                    change = trial.ChangeAmount
                });
                await session.AddOrderLogAsync(OrderLog.Create(order.Id, logJson, operatorName, nowUtc), token);

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                _logger.LogInformation("结算成功 OrderNo={OrderNo} RequestNo={RequestNo} FinalPay={FinalPay}",
                    orderNo, requestNo, trial.FinalPayAmount);
                return new CheckoutResult(orderNo, requestNo, order.Status, trial, order.Id, Replayed: false);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>构建试算结果：initContext 取会员品牌等级价 + 计价引擎 + 支付归一。</summary>
    private async Task<TrialResult> BuildTrialAsync(
        IPersistenceSession session, TrialRequest request, CancellationToken ct, bool requirePayment)
    {
        if (request.Items is null || request.Items.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "购物车不能为空。");
        }

        // 会员品牌等级 → levelCode（旧版 initContext）
        Dictionary<long, string> brandLevels = [];
        if (request.MemberId is > 0)
        {
            var levels = await session.ListMemberBrandLevelsByMemberAsync(request.MemberId.Value, ct);
            foreach (var level in levels)
            {
                if (long.TryParse(level.Brand, out var brandId))
                {
                    brandLevels[brandId] = level.LevelCode;
                }
            }
        }

        // 服务端按 SKU 等级价与品牌价券开关重算会员价/券额（防止前端篡改，严格对齐 D-021）
        var allLevelPrices = await session.ListSkuLevelPricesAsync(ct);
        var brandCouponMap = (await session.ListProductBrandsAsync(ct))
            .ToDictionary(b => b.Id, b => b.CouponEnabled);
        var cartGoodsIds = request.Items.Select(x => x.GoodsId).Distinct().ToList();
        var productMap = (await session.FindProductsByIdsAsync(cartGoodsIds, ct))
            .ToDictionary(x => x.Id);

        var hasMember = request.MemberId is > 0;
        var engineItems = new List<PosCalculationEngine.Item>(request.Items.Count);
        foreach (var cart in request.Items)
        {
            productMap.TryGetValue(cart.GoodsId, out var product);
            var effectiveBrandId = product?.BrandId ?? cart.BrandId;
            var brandAllowsCoupon = !effectiveBrandId.HasValue
                || !brandCouponMap.TryGetValue(effectiveBrandId.Value, out var ce)
                || ce;

            var retailPrice = product?.SalePrice ?? cart.MemberPrice ?? 0m;
            decimal? memberPrice = hasMember ? cart.MemberPrice : retailPrice;
            decimal? couponAmount = hasMember && brandAllowsCoupon ? cart.CouponAmount : 0m;
            if (hasMember && effectiveBrandId is { } bid && brandLevels.TryGetValue(bid, out var levelCode))
            {
                var lp = allLevelPrices.FirstOrDefault(x => x.SkuId == cart.GoodsId &&
                    string.Equals(x.LevelCode, levelCode, StringComparison.OrdinalIgnoreCase));
                if (lp is not null)
                {
                    memberPrice = lp.MemberPrice;
                    couponAmount = brandAllowsCoupon ? lp.MemberCoupon : 0m;
                }
            }

            var costPrice = product is not null
                ? (product.AvgCostPrice > 0m ? product.AvgCostPrice : product.PurchasePrice)
                : 0m;

            engineItems.Add(new PosCalculationEngine.Item
            {
                GoodsId = cart.GoodsId,
                GoodsName = product?.Name ?? cart.GoodsName,
                BrandId = effectiveBrandId,
                RetailPrice = retailPrice,
                SalePrice = retailPrice,
                CostPrice = costPrice,
                Quantity = cart.Quantity,
                IsDiscountParticipable = product?.IsDiscountParticipable ?? cart.IsDiscountParticipable,
                IsCombo = product?.IsCombo ?? cart.IsCombo,
                MemberPrice = memberPrice,
                CouponAmount = couponAmount
            });
        }

        var rule = request.VoucherRule is null ? null : new PosCalculationEngine.VoucherRule
        {
            ThresholdAmount = request.VoucherRule.ThresholdAmount,
            DiscountAmount = request.VoucherRule.DiscountAmount
        };
        var priced = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items = engineItems,
            VoucherCount = request.VoucherCount,
            VoucherRule = rule,
            ManualDeduct = request.ManualDeduct,
            WaiveCoupon = request.WaiveCoupon
        });

        // 支付归一（D-01）：试算不要求支付方式，支付信息仅在结算弹窗录入；
        // 结算（requirePayment=true）仍走同一 Normalize 做完整校验与找零分摊。
        var paymentInputs = (request.Payments ?? [])
            .Select(x => new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = x.PayMethodCode, PayTag = x.PayTag, OriginalAmount = x.Amount
            }).ToList();
        var normalized = paymentInputs.Count == 0 && !requirePayment
            ? EmptyPaymentNormalization(priced.FinalPayAmount)
            : PaymentNormalizer.Normalize(
                paymentInputs,
                priced.FinalPayAmount,
                requireMemberForAsset: request.MemberId is > 0);

        return new TrialResult(
            priced.TotalRetailAmount, priced.TotalMemberAmount, priced.TotalPrivilegeAmount, priced.TotalCostAmount,
            priced.ActualCouponDeduct, priced.WaivedCouponAmount, priced.ParticipatingAmount,
            priced.VoucherDeduct, priced.ManualDeduct, priced.FinalPayAmount,
            normalized.TotalPaid, normalized.ChangeAmount, normalized.NetReceived,
            normalized.Payments.Select(ToPaymentView).ToList(),
            priced.Items.Select(x => new LineView(
                x.GoodsId, x.GoodsName, x.Quantity, x.RetailPrice, x.MemberPrice, x.CouponAmount, x.SubTotalMember)).ToList());
    }

    /// <summary>试算无支付信息时的零支付结果：仅展示商品金额与优惠，支付/找零留待结算弹窗。</summary>
    private static PaymentNormalizer.Result EmptyPaymentNormalization(decimal finalPay) => new()
    {
        Payments = [],
        TotalPaid = 0m,
        ChangeAmount = 0m,
        NetReceived = 0m
    };

    private static PaymentView ToPaymentView(SalesOrderPay pay)
        => new(pay.PayMethodCode, pay.PayMethodName, pay.PayTag, pay.OriginalAmount, pay.NetAmount, pay.ChangeAllocated);

    private static PaymentView ToPaymentView(PaymentNormalizer.NormalizedPayment pay)
        => new(pay.PayMethodCode, pay.PayMethodName, pay.PayTag, pay.OriginalAmount, pay.NetAmount, pay.ChangeAllocated);

    private async Task DeductSaleInventoryAsync(
        IPersistenceSession session,
        string orderNo,
        IReadOnlyList<CartLineRequest> cartItems,
        IReadOnlyList<LineView> pricedLines,
        string operatorName,
        DateTime utcNow,
        CancellationToken ct)
    {
        var itemProductIds = cartItems.Select(x => x.GoodsId).Distinct().ToList();
        var itemProducts = (await session.FindProductsByIdsAsync(itemProductIds, ct))
            .ToDictionary(x => x.Id);

        var comboGoodsIds = cartItems
            .Where(x => x.IsCombo || (itemProducts.TryGetValue(x.GoodsId, out var p) && p.IsCombo))
            .Select(x => x.GoodsId)
            .Distinct()
            .ToList();

        var comboMap = (await session.ListCombosByGoodsIdsAsync(comboGoodsIds, ct))
            .GroupBy(x => x.ComboGoodsId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var subIds = comboMap.Values.SelectMany(x => x).Select(x => x.SubGoodsId).Distinct().ToList();
        var subProducts = (await session.FindProductsByIdsAsync(subIds, ct))
            .ToDictionary(x => x.Id);

        var pendingLogs = new List<(long GoodsId, string GoodsName, string? Barcode, decimal DeltaQty, string Remark)>();
        var affectedGoodsIds = new HashSet<long>(itemProductIds);

        foreach (var cart in cartItems)
        {
            itemProducts.TryGetValue(cart.GoodsId, out var goods);
            var isCombo = cart.IsCombo || (goods?.IsCombo ?? false);

            if (isCombo)
            {
                if (!comboMap.TryGetValue(cart.GoodsId, out var combos) || combos.Count == 0)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐商品未配置子明细: {cart.GoodsName}");
                }

                var comboRows = await session.DeductStockAtomicallyAsync(cart.GoodsId, cart.Quantity, ct);
                if (comboRows == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"套餐“{cart.GoodsName}”可售配额不足。");
                }

                pendingLogs.Add((cart.GoodsId, goods?.Name ?? cart.GoodsName, goods?.Barcode ?? cart.Barcode,
                    -cart.Quantity, "售出扣除套餐配额"));

                foreach (var combo in combos)
                {
                    if (!subProducts.TryGetValue(combo.SubGoodsId, out var subGoods))
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐子商品不存在: {combo.SubGoodsId}");
                    }

                    var subQty = PosMath.RoundHalfUp(cart.Quantity * combo.SubGoodsQty, PosMath.QuantityScale);
                    var subRows = await session.DeductStockAtomicallyAsync(subGoods.Id, subQty, ct);
                    if (subRows == 0)
                    {
                        throw new BusinessException(BizErrorCode.InsufficientStock, $"套餐子商品“{subGoods.Name}”库存不足。");
                    }

                    affectedGoodsIds.Add(subGoods.Id);
                    pendingLogs.Add((subGoods.Id, subGoods.Name, subGoods.Barcode, -subQty, "套餐售出联动扣除实物"));
                }
            }
            else
            {
                var rows = await session.DeductStockAtomicallyAsync(cart.GoodsId, cart.Quantity, ct);
                if (rows == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"商品“{cart.GoodsName}”库存不足。");
                }

                pendingLogs.Add((cart.GoodsId, goods?.Name ?? cart.GoodsName, goods?.Barcode ?? cart.Barcode,
                    -cart.Quantity, "收银台售出"));
            }
        }

        // 扣库后统一读取最新库存（1:1 复刻 GmsStockCommandService.saveStockLogs 的 int 截断）
        var latestProducts = (await session.FindProductsByIdsAsync(affectedGoodsIds.ToList(), ct))
            .ToDictionary(x => x.Id);

        foreach (var entry in pendingLogs)
        {
            var afterInt = latestProducts.TryGetValue(entry.GoodsId, out var latest) ? (int)latest.Stock : 0;
            await session.AddStockLogAsync(StockLog.Create(
                entry.GoodsId, entry.GoodsName, entry.Barcode, InventoryDoc.TypeSale,
                entry.DeltaQty, afterInt, orderNo, entry.Remark, operatorName, 0m, 0m, utcNow), ct);
        }

        // 写销售出库单据 XS-{orderNo}（D-027 #7 复用 P2.3 inventory_doc）
        var docNo = $"{InventoryDoc.PrefixFor(InventoryDoc.TypeSale)}{orderNo}";
        var doc = InventoryDoc.Create(docNo, InventoryDoc.TypeSale, operatorName, $"front desk settlement, order: {orderNo}", utcNow);
        decimal totalCost = 0m;
        int totalQty = 0;

        foreach (var cart in cartItems)
        {
            itemProducts.TryGetValue(cart.GoodsId, out var goods);
            var cost = goods is null ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
            var intQty = (int)cart.Quantity;
            totalCost += cost * intQty;
            totalQty -= intQty;

            var afterStock = latestProducts.TryGetValue(cart.GoodsId, out var latest) ? (long)(int)latest.Stock : 0L;
            var preStock = afterStock + intQty;
            await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                docNo, cart.GoodsId, goods?.Name ?? cart.GoodsName, goods?.Barcode ?? cart.Barcode,
                -intQty, cost, preStock, afterStock, utcNow), ct);
        }

        doc.SetTotals(totalQty, -totalCost, utcNow);
        await session.AddInventoryDocAsync(doc, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
