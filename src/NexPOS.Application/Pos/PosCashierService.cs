using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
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
        => ExecuteCheckoutCoreAsync(request, deferredQuantity: false, ct);

    /// <summary>
    /// 商品寄存（延迟提货）正式结算：1:1 复刻 V1.0.14 CheckoutOrchestrator.orchestrateDeferredQuantity。
    /// 走统一计价引擎与组合支付，确认销售收入并生成正式 QDP 订单（可打小票、可从办理流水直查），
    /// 但**不扣减实体库存**，而是同事务逐条明细授予会员商品寄存权益（QUANTITY）。
    /// </summary>
    public Task<CheckoutResult> CheckoutDeferredQuantityAsync(CheckoutRequest request, CancellationToken ct = default)
        => ExecuteCheckoutCoreAsync(request, deferredQuantity: true, ct);

    private Task<CheckoutResult> ExecuteCheckoutCoreAsync(CheckoutRequest request, bool deferredQuantity, CancellationToken ct)
    {
        if (deferredQuantity)
        {
            var allowed = _currentUser.HasPermission(PermissionCatalog.PosCashier) ||
                          _currentUser.HasPermission(PermissionCatalog.MemberEdit) ||
                          _currentUser.HasPermission(PermissionCatalog.MemberAdd);
            if (!allowed)
            {
                throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有办理商品寄存的权限。");
            }
        }
        else
        {
            _currentUser.EnsurePermission(PermissionCatalog.PosCashier);
        }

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

            if (deferredQuantity && (request.Trial.MemberId is null || request.Trial.MemberId.Value <= 0))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "商品寄存必须关联会员。");
            }

            // 计价 + 支付归一（与试算同一入口；结算强制要求支付方式）
            var trial = await BuildTrialAsync(session, request.Trial, token, requirePayment: true);

            await session.BeginTransactionAsync(token);
            try
            {
                var nowUtc = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var prefix = deferredQuantity ? "QDP" : OrderPrefix;
                var sequence = await session.NextDocumentSequenceAsync(prefix, localNow.ToString("yyyyMMdd"), nowUtc, token);
                var orderNo = DocumentSequence.ComposeOrderNo(prefix, localNow, sequence);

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
                    request.Remark ?? (deferredQuantity ? "商品寄存单" : null), nowUtc, operatorName, nowUtc);
                await session.AddSalesOrderAsync(order, token);
                await session.SaveChangesAsync(token); // 取得 order.Id

                // 明细（写入吊牌单价 SalePrice、实际成交单价 GoodsPrice 与锁定成本 PurchasePrice；按索引配对支持同商品多行）
                var persistedItems = new List<SalesOrderItem>(trial.Lines.Count);
                for (var lineIdx = 0; lineIdx < trial.Lines.Count; lineIdx++)
                {
                    var line = trial.Lines[lineIdx];
                    var cart = lineIdx < request.Trial.Items.Count
                        ? request.Trial.Items[lineIdx]
                        : request.Trial.Items.First(x => x.GoodsId == line.GoodsId);
                    var item = SalesOrderItem.Create(
                        orderNo, line.GoodsId, line.BrandId ?? cart.BrandId, cart.Barcode, line.GoodsName,
                        line.MemberPrice, line.RetailPrice, line.CostPrice, line.MemberPrice,
                        PosMath.RoundHalfUp(line.CouponAmount * line.Quantity), line.Quantity, cart.CategoryId, cart.CategoryName);
                    await session.AddSalesOrderItemAsync(item, token);
                    persistedItems.Add(item);
                }

                // 支付流水（D-01：净入账/找零分摊不被覆盖）
                foreach (var p in trial.Payments)
                {
                    var pay = SalesOrderPay.Create(
                        orderNo, p.PayMethodCode, p.PayMethodName, p.PayTag,
                        p.OriginalAmount, p.NetAmount, p.ChangeAllocated, nowUtc);
                    await session.AddSalesOrderPayAsync(pay, token);
                }

                if (deferredQuantity)
                {
                    // 1:1 复刻 grantDeferredQuantityRights：确认收入但不扣实体库存，逐明细授予 QUANTITY 寄存权益
                    await session.SaveChangesAsync(token); // 确保 detail.Id 已生成
                    foreach (var item in persistedItems)
                    {
                        var brandId = item.BrandId ?? 0L;
                        // STAB-13: item.GoodsPrice 已是核券后的会员成交单价，严禁再减去 item.Coupon 导致绿叶商品实付归零！
                        var lineSale = PosMath.RoundHalfUp(item.SalePrice * item.Quantity);
                        var linePay = Math.Max(0m, PosMath.RoundHalfUp(item.GoodsPrice * item.Quantity));
                        var right = MemberQuantityRight.Create(
                            memberId, brandId, null, item.GoodsName,
                            item.GoodsId, item.GoodsName, item.Quantity,
                            lineSale, linePay, $"{orderNo}-RIGHT-{item.Id}",
                            "DEFERRED_QUANTITY_PURCHASE", operatorName, nowUtc);
                        await session.AddMemberQuantityRightAsync(right, token);
                        await session.SaveChangesAsync(token);

                        await session.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                            right.Id, memberId, "PURCHASE", right.TotalQty, right.RemainingQty,
                            orderNo, operatorName, $"办理寄存（订单 {orderNo}）", nowUtc), token);
                    }
                }
                else
                {
                    // 扣库存 CAS + 套餐子品联动 + 库存单据与流水（1:1 复刻 GmsStockCommandService.deductStockMutation，D-027 #7）
                    await DeductSaleInventoryAsync(session, orderNo, request.Trial.Items, trial.Lines, operatorName, nowUtc, token);
                }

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

                    // DEF-025 / DEF-023：按选定规则 ID 精准核销未过期满减券，写入 order_no 与 use_time
                    if (request.Trial.VoucherCount > 0)
                    {
                        var effectiveRuleId = request.Trial.VoucherRule?.RuleId is > 0
                            ? request.Trial.VoucherRule.RuleId.Value
                            : DefaultVoucherRuleId;
                        var dbRule = await session.FindCouponRuleByIdAsync(effectiveRuleId, token);
                        var validDays = dbRule?.ValidDays ?? 0;
                        var consumed = await session.ConsumeMemberCouponsAsync(
                            memberId, orderNo, request.Trial.VoucherCount, nowUtc, effectiveRuleId, validDays, token);
                        if (consumed < request.Trial.VoucherCount)
                        {
                            throw new BusinessException(BizErrorCode.CouponNotEnough, "会员满减券不足或已过期。");
                        }

                        var remainingVouchers = await session.CountUnusedMemberCouponsAsync(memberId, token);
                        await session.AddMemberLogAsync(MemberLog.Create(
                            memberId, member.Name, member.Phone, "VOUCHER", "CONSUME",
                            -request.Trial.VoucherCount, remainingVouchers,
                            $"核销满减券 | 规则ID:{effectiveRuleId} | 张数:{request.Trial.VoucherCount}",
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
                                orderNo, deferredQuantity ? "商品寄存余额支付" : "收银余额支付", nowUtc), token);
                        await session.AddMemberLogAsync(MemberLog.Create(
                            memberId, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balanceAfter, deferredQuantity ? "商品寄存支付扣除" : "收银台支付扣除", operatorName, nowUtc, orderNo, 0m), token);
                    }
                }

                // 审计日志 SETTLE_SUCCESS（含 payMethods/finalPay/totalPaid/change，聚合扫码携带 :PayTag 对齐原版）
                var payMethods = string.Join(",", trial.Payments
                    .Select(x => string.IsNullOrWhiteSpace(x.PayTag) ? x.PayMethodCode : $"{x.PayMethodCode}:{x.PayTag}")
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                var logJson = global::System.Text.Json.JsonSerializer.Serialize(new
                {
                    action = deferredQuantity ? "DEFERRED_QUANTITY_SETTLE" : "SETTLE_SUCCESS",
                    orderNo,
                    payMethods,
                    finalPay = trial.FinalPayAmount,
                    totalPaid = trial.TotalPaid,
                    change = trial.ChangeAmount
                });
                await session.AddOrderLogAsync(OrderLog.Create(order.Id, logJson, operatorName, nowUtc), token);

                // 同事务累计收银确认的会员升级计划（TARGET）进度并执行等级只升不降自动晋升（普通结算触发，寄存不自动触发）
                if (!deferredQuantity && hasMember && request.SelectedTargetPlanIds is { Count: > 0 })
                {
                    await ApplySelectedTargetPlansAsync(
                        session, memberId, orderNo, persistedItems, request.SelectedTargetPlanIds, operatorName, nowUtc, token);
                }

                if (hasMember)
                {
                    await session.MarkCloudSyncOutboxAsync(memberId, CloudMemberSyncOutbox.OpUpsert, nowUtc, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                _logger.LogInformation("结算成功 OrderNo={OrderNo} Deferred={Deferred} RequestNo={RequestNo} FinalPay={FinalPay}",
                    orderNo, deferredQuantity, requestNo, trial.FinalPayAmount);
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
        // STAB-18: 散客禁止核销满减券；使用满减券时必须提供有效规则
        if (!hasMember && request.VoucherCount > 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "散客不可使用满减券，请先绑定会员。");
        }
        if (request.VoucherCount > 0 && request.VoucherRule is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "使用满减券时必须指定有效的券规则。");
        }

        var engineItems = new List<PosCalculationEngine.Item>(request.Items.Count);
        foreach (var cart in request.Items)
        {
            if (!productMap.TryGetValue(cart.GoodsId, out var product))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{cart.GoodsName}】(ID:{cart.GoodsId})不存在或已删除，请刷新购物车后重试。");
            }

            // STAB-16: 拦截已下架或停用的商品参与收银/寄存
            if (string.Equals(product.Status, Product.StatusUnShelve, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(product.Status, Product.StatusDisabled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{product.Name}】已下架或停用，不可销售。");
            }

            var normalizedQty = PosMath.RoundHalfUp(cart.Quantity, PosMath.QuantityScale);
            if (normalizedQty <= 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{product.Name}】购买数量必须大于 0。");
            }

            if (cart.MemberPrice is < 0m || cart.CouponAmount is < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "商品单价与会员券额不能为负数。");
            }

            var effectiveBrandId = product.BrandId ?? cart.BrandId;
            // DEF-024 (D-04): 仅当商品归属品牌存在且 CouponEnabled == true 时允许扣券，无品牌或未配置一律归零
            var brandAllowsCoupon = effectiveBrandId.HasValue
                && brandCouponMap.TryGetValue(effectiveBrandId.Value, out var ce)
                && ce;

            var retailPrice = product.SalePrice;
            // L-01: 服务端强制以 SKU 等级价表为唯一权威，未命中等级价时回落零售价且券额归零，绝不信任客户端旧会员价/券额
            decimal? memberPrice = retailPrice;
            decimal? couponAmount = 0m;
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

            var costPrice = product.AvgCostPrice > 0m ? product.AvgCostPrice : product.PurchasePrice;

            engineItems.Add(new PosCalculationEngine.Item
            {
                GoodsId = cart.GoodsId,
                GoodsName = product.Name,
                BrandId = effectiveBrandId,
                RetailPrice = retailPrice,
                SalePrice = retailPrice,
                CostPrice = costPrice,
                Quantity = normalizedQty,
                IsDiscountParticipable = product.IsDiscountParticipable,
                IsCombo = product.IsCombo,
                MemberPrice = memberPrice,
                CouponAmount = couponAmount
            });
        }

        // DEF-025 / A-07: 使用满减券时强制回查数据库 CouponRule 权威门槛与减免额，防止绕过校验
        PosCalculationEngine.VoucherRule? rule = null;
        if (request.VoucherRule is not null || request.VoucherCount > 0)
        {
            if (request.VoucherRule?.RuleId is > 0)
            {
                var dbRule = await session.FindCouponRuleByIdAsync(request.VoucherRule.RuleId.Value, ct)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "所选满减券规则不存在。");
                rule = new PosCalculationEngine.VoucherRule
                {
                    ThresholdAmount = dbRule.ThresholdAmount,
                    DiscountAmount = dbRule.DiscountAmount
                };
            }
            else if (request.VoucherCount > 0)
            {
                var dbRule = await session.FindCouponRuleByIdAsync(DefaultVoucherRuleId, ct);
                if (dbRule is not null)
                {
                    rule = new PosCalculationEngine.VoucherRule
                    {
                        ThresholdAmount = dbRule.ThresholdAmount,
                        DiscountAmount = dbRule.DiscountAmount
                    };
                }
                else if (request.VoucherRule is not null)
                {
                    if (request.VoucherRule.ThresholdAmount < 0m || request.VoucherRule.DiscountAmount < 0m ||
                        (request.VoucherRule.ThresholdAmount > 0m && request.VoucherRule.DiscountAmount > request.VoucherRule.ThresholdAmount))
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "满减券门槛与减免金额无效。");
                    }
                    rule = new PosCalculationEngine.VoucherRule
                    {
                        ThresholdAmount = request.VoucherRule.ThresholdAmount,
                        DiscountAmount = request.VoucherRule.DiscountAmount
                    };
                }
            }
        }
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
            priced.Items.Select((x, idx) => new LineView(
                x.GoodsId, x.GoodsName, x.Quantity, x.RetailPrice, x.MemberPrice, x.CouponAmount, x.SubTotalMember,
                idx < engineItems.Count ? engineItems[idx].BrandId : engineItems.FirstOrDefault(e => e.GoodsId == x.GoodsId)?.BrandId,
                x.CostPrice)).ToList());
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

    /// <summary>
    /// 1:1 复刻 V1.0.14 AutomaticTargetContributionService.contribute：
    /// 仅按已落库订单明细的 (GoodsPrice * Quantity - Coupon) 按品牌聚合计入（整单优惠与满减券不扣减升级进度），
    /// 校验计划归属与同品牌单选守卫，达标后按「只升不降」原则自动晋升会员品牌等级。
    /// </summary>
    private static async Task ApplySelectedTargetPlansAsync(
        IPersistenceSession session,
        long memberId,
        string orderNo,
        IReadOnlyList<SalesOrderItem> persistedItems,
        IReadOnlyList<long> selectedPlanIds,
        string operatorName,
        DateTime utcNow,
        CancellationToken ct)
    {
        var distinctPlanIds = selectedPlanIds.Where(id => id > 0).Distinct().ToList();
        if (distinctPlanIds.Count == 0 || persistedItems.Count == 0)
        {
            return;
        }

        var brandIds = persistedItems
            .Where(x => x.BrandId.HasValue && x.BrandId.Value > 0)
            .Select(x => x.BrandId!.Value)
            .Distinct()
            .ToList();
        if (brandIds.Count == 0)
        {
            return;
        }

        var candidates = await session.ListActiveMemberTargetPlansByMemberAndBrandsAsync(memberId, brandIds, ct);
        var candidateMap = candidates.ToDictionary(x => x.Id);

        var selectedPlans = new List<MemberTargetPlan>(distinctPlanIds.Count);
        foreach (var planId in distinctPlanIds)
        {
            if (!candidateMap.TryGetValue(planId, out var plan))
            {
                throw new BusinessException(BizErrorCode.StateConflict, "所选会员升级计划已不可计入本单，请刷新后重新确认。");
            }
            selectedPlans.Add(plan);
        }

        if (selectedPlans.GroupBy(x => x.BrandId).Any(g => g.Count() > 1))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "同一品牌只能确认一个升级计划计入本单。");
        }

        // 按品牌汇总明细净额：sum(max(0, GoodsPrice * Quantity) - Coupon)，整单优惠与满减券不扣减 TARGET 进度
        var brandNetAmounts = new Dictionary<long, decimal>();
        foreach (var item in persistedItems)
        {
            if (!item.BrandId.HasValue || item.BrandId.Value <= 0)
            {
                continue;
            }

            // STAB-13: item.GoodsPrice 已是核券后的会员成交单价，不再重复扣减 item.Coupon
            var lineNet = Math.Max(0m, PosMath.RoundHalfUp(item.GoodsPrice * item.Quantity));
            brandNetAmounts[item.BrandId.Value] = PosMath.RoundHalfUp(
                brandNetAmounts.GetValueOrDefault(item.BrandId.Value) + lineNet);
        }

        foreach (var plan in selectedPlans)
        {
            var amount = brandNetAmounts.GetValueOrDefault(plan.BrandId);
            if (amount <= 0m)
            {
                continue;
            }

            var requestKey = $"{orderNo}-TARGET-{plan.Id}";
            if (await session.ExistsMemberTargetProgressLogByRequestNoAsync(requestKey, ct))
            {
                continue;
            }

            var justAchieved = plan.AddContribution(amount, utcNow);
            await session.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                plan.Id,
                memberId,
                amount,
                plan.CurrentAmount,
                orderNo,
                operatorName,
                "普通结算经收银确认按品牌明细计入",
                utcNow,
                MemberTargetProgressLog.ActionSaleContribution,
                requestKey), ct);

            if (justAchieved)
            {
                await MemberTierPromotionHelper.ActivateTierIfHigherAsync(
                    session, memberId, plan.BrandId, plan.UpgradeLevelCode, utcNow, ct);
            }
        }
    }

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
            latestProducts.TryGetValue(entry.GoodsId, out var latest);
            var afterInt = latest is not null ? (int)latest.Stock : 0;
            var isComboHeader = latest?.IsCombo == true;
            var unitCost = (latest is null || isComboHeader)
                ? 0m
                : (latest.AvgCostPrice > 0m ? latest.AvgCostPrice : latest.PurchasePrice);
            var totalCostImpact = PosMath.RoundHalfUp(unitCost * entry.DeltaQty);
            await session.AddStockLogAsync(StockLog.Create(
                entry.GoodsId, entry.GoodsName, entry.Barcode, InventoryDoc.TypeSale,
                entry.DeltaQty, afterInt, orderNo, entry.Remark, operatorName, unitCost, totalCostImpact, utcNow), ct);
        }

        // 写销售出库单据 XS-{orderNo}（D-027 #7 复用 P2.3 inventory_doc）
        var docNo = $"{InventoryDoc.PrefixFor(InventoryDoc.TypeSale)}{orderNo}";
        var doc = InventoryDoc.Create(docNo, InventoryDoc.TypeSale, operatorName, $"front desk settlement, order: {orderNo}", utcNow);
        decimal totalCost = 0m;
        int totalQty = 0;

        foreach (var cart in cartItems)
        {
            itemProducts.TryGetValue(cart.GoodsId, out var goods);
            var isCombo = cart.IsCombo || (goods?.IsCombo ?? false);
            var intQty = (int)cart.Quantity;

            // DEF-032: 统一 InventoryDoc.TotalQty 为正数绝对件数，并同步累加商品销量 Product.Sales
            if (intQty > 0)
            {
                await session.AdjustProductSalesAtomicallyAsync(cart.GoodsId, intQty, ct);
            }

            if (isCombo)
            {
                var afterComboStock = latestProducts.TryGetValue(cart.GoodsId, out var latestCombo) ? (long)(int)latestCombo.Stock : 0L;
                var preComboStock = afterComboStock + intQty;
                totalQty += Math.Abs(intQty);
                // DEF-032: 与 OrderRefundService 套餐退货回库对称，套餐主品单据成本记 0，实物成本按子品累加
                await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, cart.GoodsId, goods?.Name ?? cart.GoodsName, goods?.Barcode ?? cart.Barcode,
                    -intQty, 0m, preComboStock, afterComboStock, utcNow), ct);

                if (comboMap.TryGetValue(cart.GoodsId, out var combos))
                {
                    foreach (var combo in combos)
                    {
                        if (!subProducts.TryGetValue(combo.SubGoodsId, out var subGoods)) continue;
                        var subIntQty = (int)PosMath.RoundHalfUp(cart.Quantity * combo.SubGoodsQty, PosMath.QuantityScale);
                        var subCost = subGoods.AvgCostPrice > 0m ? subGoods.AvgCostPrice : subGoods.PurchasePrice;
                        totalCost = PosMath.RoundHalfUp(totalCost + subCost * subIntQty);
                        totalQty += Math.Abs(subIntQty);

                        var afterSubStock = latestProducts.TryGetValue(subGoods.Id, out var latestSub) ? (long)(int)latestSub.Stock : 0L;
                        var preSubStock = afterSubStock + subIntQty;
                        await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                            docNo, subGoods.Id, subGoods.Name, subGoods.Barcode,
                            -subIntQty, subCost, preSubStock, afterSubStock, utcNow), ct);
                    }
                }
            }
            else
            {
                var cost = goods is null ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
                totalCost = PosMath.RoundHalfUp(totalCost + cost * intQty);
                totalQty += Math.Abs(intQty);

                var afterStock = latestProducts.TryGetValue(cart.GoodsId, out var latest) ? (long)(int)latest.Stock : 0L;
                var preStock = afterStock + intQty;
                await session.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, cart.GoodsId, goods?.Name ?? cart.GoodsName, goods?.Barcode ?? cart.Barcode,
                    -intQty, cost, preStock, afterStock, utcNow), ct);
            }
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
