using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.Members;

/// <summary>
/// R3.6 会员资产与复杂权益应用服务：
/// 1) 会员充值 / D-036 负数扣减 / D-05 精准红冲（BALANCE / COUPON / VOUCHER）；
/// 2) 品牌权益档位（QUANTITY / TARGET）与金额权益包（AMOUNT）配置 CRUD；
/// 3) 会员数量权益、金额权益与目标升级计划完整生命周期（含自动晋升与库存联动）。
/// </summary>
public sealed class MemberAssetBenefitService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _session;

    public MemberAssetBenefitService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession session)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _session = session;
    }

    private string ResolveOperator(string? operatorName)
    {
        if (!string.IsNullOrWhiteSpace(operatorName))
        {
            return operatorName.Trim();
        }

        return _session.Current?.Username ?? "system";
    }

    // ==================== 1. 满减券规则辅助 ====================

    public async Task<List<CouponRuleDto>> ListCouponRulesAsync(bool onlyEnabled = false, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var rules = await db.ListCouponRulesAsync(ct);
        if (onlyEnabled)
        {
            rules = rules.Where(x => x.Enabled).ToList();
        }

        return rules.Select(r => new CouponRuleDto(r.Id, r.Name, r.ThresholdAmount, r.DiscountAmount, r.ValidDays, r.Enabled, r.Remark)).ToList();
    }

    public async Task<CouponRuleDto> CreateCouponRuleAsync(string name, decimal thresholdAmount, decimal discountAmount, int validDays = 365, string? remark = null, CancellationToken ct = default)
    {
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var rule = CouponRule.Create(name, thresholdAmount, discountAmount, validDays, true, remark, DateTime.UtcNow);
            await db.AddCouponRuleAsync(rule, token);
            await db.SaveChangesAsync(token);
            return new CouponRuleDto(rule.Id, rule.Name, rule.ThresholdAmount, rule.DiscountAmount, rule.ValidDays, rule.Enabled, rule.Remark);
        }, ct);
    }

    // ==================== 2. 会员充值 / 负数扣减 (D-036) / 精准红冲 (D-05) ====================

    public async Task<MemberRechargeResult> RechargeAsync(MemberRechargeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var type = (request.Type ?? string.Empty).Trim().ToUpperInvariant();
        if (type is not (RechargeOrder.TypeBalance or RechargeOrder.TypeCoupon or RechargeOrder.TypeVoucher))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "充值类型仅支持 BALANCE / COUPON / VOUCHER。");
        }

        var operatorName = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可办理充值或扣减。");
                }

                var now = DateTime.UtcNow;
                var bizDate = DateTime.Now.ToString("yyyyMMdd");
                var seq = await db.NextDocumentSequenceAsync("RC", bizDate, now, token);
                var orderNo = $"RC{bizDate}{seq:D4}";

                decimal orderAmount;
                decimal orderGiftCoupon = 0m;
                decimal orderRealAmount;

                if (type == RechargeOrder.TypeBalance)
                {
                    var amount = PosMath.RoundHalfUp(request.Amount);
                    var gift = PosMath.RoundHalfUp(request.GiftCoupon);
                    if (amount == 0m)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "余额充值/扣减金额不能为 0。");
                    }

                    if (amount < 0m)
                    {
                        // D-036 负数扣减
                        if (gift != 0m)
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, "余额负数扣减时不得同时设置赠送会员券。");
                        }

                        member.ApplyBalanceDelta(amount, operatorName, now);
                        orderAmount = amount;
                        orderRealAmount = 0m;
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "BALANCE", "ADJUST", amount, member.Balance,
                            string.IsNullOrWhiteSpace(request.Remark) ? "余额负数扣减" : request.Remark,
                            operatorName, now, orderNo, 0m), token);
                    }
                    else
                    {
                        if (gift < 0m)
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, "赠送会员券不得为负数。");
                        }

                        var realAmt = PosMath.RoundHalfUp(request.RealAmount ?? amount);
                        if (realAmt < 0m)
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, "实收金额不得为负数。");
                        }

                        member.ApplyBalanceDelta(amount, operatorName, now);
                        orderAmount = amount;
                        orderGiftCoupon = gift;
                        orderRealAmount = realAmt;

                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "BALANCE", "RECHARGE", amount, member.Balance,
                            string.IsNullOrWhiteSpace(request.Remark) ? "会员余额充值" : request.Remark,
                            operatorName, now, orderNo, realAmt), token);

                        if (gift > 0m)
                        {
                            member.ApplyCouponDelta(gift, operatorName, now);
                            await db.AddMemberLogAsync(MemberLog.Create(
                                member.Id, member.Name, member.Phone,
                                "COUPON", "GIFT", gift, member.Coupon,
                                $"余额充值赠送（单号 {orderNo}）",
                                operatorName, now, orderNo, null), token);
                        }
                    }
                }
                else if (type == RechargeOrder.TypeCoupon)
                {
                    var amount = PosMath.RoundHalfUp(request.Amount);
                    if (amount == 0m)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "会员券充值/扣减金额不能为 0。");
                    }

                    if (amount < 0m)
                    {
                        // D-036 负数扣减
                        member.ApplyCouponDelta(amount, operatorName, now);
                        orderAmount = amount;
                        orderGiftCoupon = 0m;
                        orderRealAmount = 0m;
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "COUPON", "ADJUST", amount, member.Coupon,
                            string.IsNullOrWhiteSpace(request.Remark) ? "会员券负数扣减" : request.Remark,
                            operatorName, now, orderNo, 0m), token);
                    }
                    else
                    {
                        var realAmt = PosMath.RoundHalfUp(request.RealAmount ?? amount);
                        if (realAmt < 0m)
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, "实收金额不得为负数。");
                        }

                        member.ApplyCouponDelta(amount, operatorName, now);
                        orderAmount = amount;
                        orderGiftCoupon = amount;
                        orderRealAmount = realAmt;
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "COUPON", "RECHARGE", amount, member.Coupon,
                            string.IsNullOrWhiteSpace(request.Remark) ? "直充会员券" : request.Remark,
                            operatorName, now, orderNo, realAmt), token);
                    }
                }
                else // VOUCHER
                {
                    if (request.Quantity == 0)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "满减券发放/扣减张数不能为 0。");
                    }

                    if (Math.Abs(request.Quantity) > 500)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "单次满减券变动张数不得超过 500 张。");
                    }

                    var ruleId = request.RuleId ?? 0;
                    var rule = await db.FindCouponRuleByIdAsync(ruleId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "请选择有效的满减券规则。");

                    if (request.Quantity > 0)
                    {
                        for (var i = 0; i < request.Quantity; i++)
                        {
                            await db.AddMemberCouponAsync(MemberCoupon.Create(member.Id, rule.Id, now, orderNo), token);
                        }

                        await db.SaveChangesAsync(token);
                        var afterUnused = await db.CountUnusedMemberCouponsAsync(member.Id, token);
                        var realAmt = PosMath.RoundHalfUp(request.RealAmount ?? 0m);
                        orderAmount = request.Quantity;
                        orderRealAmount = Math.Max(0m, realAmt);

                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "VOUCHER", "RECHARGE", request.Quantity, afterUnused,
                            string.IsNullOrWhiteSpace(request.Remark) ? $"发放满减券【{rule.Name}】×{request.Quantity}" : request.Remark,
                            operatorName, now, orderNo, orderRealAmount), token);
                    }
                    else
                    {
                        // D-036 满减券负数扣减
                        var deductCount = Math.Abs(request.Quantity);
                        var unusedList = await db.ListUnusedMemberCouponsByRuleAsync(member.Id, rule.Id, deductCount, token);
                        if (unusedList.Count < deductCount)
                        {
                            throw new BusinessException(BizErrorCode.CouponNotEnough, $"该会员【{rule.Name}】可用满减券不足：当前仅剩 {unusedList.Count} 张，需扣减 {deductCount} 张。");
                        }

                        foreach (var coupon in unusedList)
                        {
                            coupon.MarkVoided();
                        }

                        await db.SaveChangesAsync(token);
                        var afterUnused = await db.CountUnusedMemberCouponsAsync(member.Id, token);
                        orderAmount = request.Quantity;
                        orderRealAmount = 0m;

                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "VOUCHER", "ADJUST", request.Quantity, afterUnused,
                            string.IsNullOrWhiteSpace(request.Remark) ? $"负数扣减满减券【{rule.Name}】×{deductCount}" : request.Remark,
                            operatorName, now, orderNo, 0m), token);
                    }
                }

                var order = RechargeOrder.Create(
                    orderNo, member.Id, type, orderAmount, orderGiftCoupon, orderRealAmount,
                    request.Remark, now);
                await db.AddRechargeOrderAsync(order, token);
                await db.SaveChangesAsync(token);

                var finalUnusedCount = await db.CountUnusedMemberCouponsAsync(member.Id, token);
                await db.CommitAsync(token);

                return new MemberRechargeResult(
                    orderNo, member.Id, member.Name, type,
                    orderAmount, orderGiftCoupon, orderRealAmount,
                    member.Balance, member.Coupon, finalUnusedCount, now);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<RechargeOrderAuditDto> GetRechargeOrderAsync(string orderNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "充值单号不能为空。");
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var order = await db.FindRechargeOrderByNoAsync(orderNo.Trim(), ct)
            ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到充值单据：{orderNo}");
        var member = await db.FindMemberByIdAsync(order.MemberId, ct);

        var vouchers = order.Type == RechargeOrder.TypeVoucher
            ? await db.ListMemberCouponsBySourceOrderNoAsync(order.OrderNo, ct)
            : new List<MemberCoupon>();
        var unusedCount = vouchers.Count(x => x.Status == "UNUSED");
        var usedCount = vouchers.Count(x => x.Status == "USED");

        var canVoid = true;
        string? blockReason = null;
        if (order.Status == RechargeOrder.StatusVoid)
        {
            canVoid = false;
            blockReason = "该充值单已完成红冲。";
        }
        else if (order.Amount < 0m)
        {
            canVoid = false;
            blockReason = "负数扣减调整单仅作审计留痕，不支持再次红冲。";
        }
        else if (order.Type == RechargeOrder.TypeVoucher && usedCount > 0)
        {
            canVoid = false;
            blockReason = $"本单发放的满减券已有 {usedCount} 张被核销，不可整单红冲（请改用负数扣减）。";
        }

        return new RechargeOrderAuditDto(
            order.Id, order.OrderNo, order.MemberId,
            member?.Name ?? $"会员#{order.MemberId}",
            member?.Phone ?? string.Empty,
            order.Type,
            FormatRechargeType(order.Type, order.Amount),
            order.Amount, order.GiftCoupon, order.RealAmount,
            order.Status,
            order.Status == RechargeOrder.StatusVoid ? "已红冲" : "已生效",
            order.Remark, order.CreateTime,
            vouchers.Count, unusedCount, usedCount,
            canVoid, blockReason);
    }

    public async Task<RechargeOrderAuditDto> VoidRechargeAsync(string orderNo, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "充值单号不能为空。");
        }

        var op = ResolveOperator(operatorName);

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var order = await db.FindRechargeOrderByNoAsync(orderNo.Trim(), token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到充值单据：{orderNo}");
                if (order.Status == RechargeOrder.StatusVoid)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该充值单已红冲，禁止重复操作。");
                }

                if (order.Amount < 0m)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "负数扣减单不支持红冲。");
                }

                var member = await db.FindMemberByIdAsync(order.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                var now = DateTime.UtcNow;
                var voidNote = string.IsNullOrWhiteSpace(reason) ? $"充值单红冲（{order.OrderNo}）" : $"红冲：{reason.Trim()}";

                if (order.Type == RechargeOrder.TypeBalance)
                {
                    member.ApplyBalanceDelta(-order.Amount, op, now);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "BALANCE", "VOID", -order.Amount, member.Balance,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);

                    if (order.GiftCoupon > 0m)
                    {
                        member.ApplyCouponDelta(-order.GiftCoupon, op, now);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "COUPON", "VOID", -order.GiftCoupon, member.Coupon,
                            $"红冲收回赠券（{order.OrderNo}）", op, now, order.OrderNo, null), token);
                    }
                }
                else if (order.Type == RechargeOrder.TypeCoupon)
                {
                    member.ApplyCouponDelta(-order.Amount, op, now);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "COUPON", "VOID", -order.Amount, member.Coupon,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);
                }
                else if (order.Type == RechargeOrder.TypeVoucher)
                {
                    // D-05 精准红冲：按 source_order_no 仅收回本单发放且未使用的满减券
                    var coupons = await db.ListMemberCouponsBySourceOrderNoAsync(order.OrderNo, token);
                    if (coupons.Count == 0)
                    {
                        throw new BusinessException(BizErrorCode.StateConflict, "未找到该单对应的满减券发放记录，无法执行精准红冲。");
                    }

                    if (coupons.Any(c => c.Status != "UNUSED"))
                    {
                        throw new BusinessException(BizErrorCode.StateConflict, "本单发放的满减券已有核销或作废记录，无法整单红冲，请改用负数扣减。");
                    }

                    foreach (var coupon in coupons)
                    {
                        coupon.MarkVoided();
                    }

                    await db.SaveChangesAsync(token);
                    var afterUnused = await db.CountUnusedMemberCouponsAsync(member.Id, token);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "VOUCHER", "VOID", -coupons.Count, afterUnused,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);
                }

                order.MarkVoid(reason);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);

        return await GetRechargeOrderAsync(orderNo, ct);
    }

    // ==================== 3. 品牌权益档位 CRUD ====================

    public async Task<List<BrandBenefitTierDto>> ListBenefitTiersAsync(string? keyword = null, long? brandId = null, string? benefitType = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var tiers = await db.ListBrandBenefitTiersAsync(ct);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct)).ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        IEnumerable<BrandBenefitTier> query = tiers;
        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.BrandId == brandId.Value);
        }

        if (!string.IsNullOrWhiteSpace(benefitType))
        {
            var t = benefitType.Trim().ToUpperInvariant();
            query = query.Where(x => x.BenefitType == t);
        }

        var result = query.Select(x =>
        {
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            var lName = !string.IsNullOrWhiteSpace(x.UpgradeLevelCode) && levels.TryGetValue(x.UpgradeLevelCode, out var ln)
                ? ln
                : x.UpgradeLevelCode ?? string.Empty;
            return new BrandBenefitTierDto(
                x.Id, x.BrandId, bName, x.BenefitType,
                x.BenefitType == BrandBenefitTier.TypeQuantity ? "数量权益" : "目标升级",
                x.Name, x.TargetQuantity, x.TargetAmount, x.SalePrice,
                x.UpgradeLevelCode, lName, x.Enabled, x.SortOrder, x.Remark, x.UpdateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            result = result.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.UpgradeLevelName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.Remark?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        return result;
    }

    public async Task<long> SaveBenefitTierAsync(SaveBenefitTierRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var now = DateTime.UtcNow;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var entity = await db.FindBrandBenefitTierByIdAsync(request.Id.Value, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的权益档位。");
                entity.Update(request.BrandId, request.BenefitType, request.Name, request.TargetQuantity, request.TargetAmount,
                    request.SalePrice, request.UpgradeLevelCode, request.Enabled, request.SortOrder, request.Remark, now);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
            else
            {
                var entity = BrandBenefitTier.Create(request.BrandId, request.BenefitType, request.Name, request.TargetQuantity, request.TargetAmount,
                    request.SalePrice, request.UpgradeLevelCode, request.Enabled, request.SortOrder, request.Remark, now);
                await db.AddBrandBenefitTierAsync(entity, token);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
        }, ct);
    }

    public async Task DeleteBenefitTierAsync(long id, CancellationToken ct = default)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var entity = await db.FindBrandBenefitTierByIdAsync(id, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的权益档位。");
            await db.RemoveBrandBenefitTierAsync(entity, token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    // ==================== 4. 金额权益包 CRUD ====================

    public async Task<List<BrandAmountPackageDto>> ListAmountPackagesAsync(string? keyword = null, long? brandId = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var pkgs = await db.ListBrandAmountPackagesAsync(ct);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<BrandAmountPackage> query = pkgs;
        if (brandId.HasValue && brandId.Value > 0)
        {
            query = query.Where(x => x.BrandId == brandId.Value);
        }

        var result = query.Select(x =>
        {
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new BrandAmountPackageDto(x.Id, x.BrandId, bName, x.Name, x.FaceAmount, x.SalePrice, x.Enabled, x.SortOrder, x.Remark, x.UpdateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            result = result.Where(x =>
                x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.Remark?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        return result;
    }

    public async Task<long> SaveAmountPackageAsync(SaveAmountPackageRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var now = DateTime.UtcNow;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var entity = await db.FindBrandAmountPackageByIdAsync(request.Id.Value, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                entity.Update(request.BrandId, request.Name, request.FaceAmount, request.SalePrice, request.Enabled, request.SortOrder, request.Remark, now);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
            else
            {
                var entity = BrandAmountPackage.Create(request.BrandId, request.Name, request.FaceAmount, request.SalePrice, request.Enabled, request.SortOrder, request.Remark, now);
                await db.AddBrandAmountPackageAsync(entity, token);
                await db.SaveChangesAsync(token);
                return entity.Id;
            }
        }, ct);
    }

    public async Task DeleteAmountPackageAsync(long id, CancellationToken ct = default)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var entity = await db.FindBrandAmountPackageByIdAsync(id, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
            await db.RemoveBrandAmountPackageAsync(entity, token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    // ==================== 5. 会员数量权益 (QUANTITY) ====================

    public async Task<List<MemberQuantityRightDto>> ListQuantityRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberQuantityRightsAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<MemberQuantityRight> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new MemberQuantityRightDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.TierId, x.TierName, x.GoodsId, x.GoodsName,
                x.TotalQty, x.RemainingQty, x.SalePrice, x.PayAmount,
                x.Status, FormatRightStatus(x.Status), x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.TierName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> PurchaseQuantityRightAsync(PurchaseQuantityRightRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            if (!string.IsNullOrWhiteSpace(request.RequestNo))
            {
                var existing = await db.FindMemberQuantityRightByRequestNoAsync(request.RequestNo.Trim(), token);
                if (existing is not null)
                {
                    return existing.Id;
                }
            }

            await db.BeginTransactionAsync(token);
            try
            {
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可购买数量权益。");
                }

                string? goodsName = null;
                if (request.GoodsId.HasValue && request.GoodsId.Value > 0)
                {
                    var goods = await db.FindProductByIdAsync(request.GoodsId.Value, token);
                    goodsName = goods?.Name;
                }

                var now = DateTime.UtcNow;
                var right = MemberQuantityRight.Create(
                    member.Id, request.BrandId, request.TierId, request.TierName,
                    request.GoodsId, goodsName, request.TotalQty, request.SalePrice, request.PayAmount,
                    request.RequestNo, request.Remark, op, now);
                await db.AddMemberQuantityRightAsync(right, token);
                await db.SaveChangesAsync(token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, member.Id, "PURCHASE", right.TotalQty, right.RemainingQty,
                    request.RequestNo, op, request.Remark ?? "办理数量权益", now), token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return right.Id;
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<MemberQuantityPickupDto> PickupQuantityRightAsync(PickupQuantityRightRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberQuantityRightByIdAsync(request.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的数量权益记录。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");

                var now = DateTime.UtcNow;
                var qty = PosMath.RoundHalfUp(request.Quantity, PosMath.QuantityScale);
                right.Pickup(qty, now);

                // 原子扣减商品库存 + 写 MEMBER_PICKUP 库存流水
                var deducted = await db.DeductStockAtomicallyAsync(goods.Id, qty, token);
                if (deducted == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（当前 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
                }

                var afterStock = PosMath.RoundHalfUp(goods.Stock - qty, PosMath.QuantityScale);
                var bizDate = DateTime.Now.ToString("yyyyMMdd");
                var seq = await db.NextDocumentSequenceAsync("QP", bizDate, now, token);
                var pickupNo = $"QP{bizDate}{seq:D4}";

                await db.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP",
                    -qty, afterStock, pickupNo,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员数量权益提货（{member.Name}）" : request.Remark,
                    op, goods.AvgCostPrice, PosMath.RoundHalfUp(-qty * goods.AvgCostPrice), now), token);

                var pickup = MemberQuantityPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, op, request.Remark, now);
                await db.AddMemberQuantityPickupAsync(pickup, token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, member.Id, "PICKUP", -qty, right.RemainingQty,
                    pickupNo, op, $"提货 {goods.Name} ×{qty:0.##}", now), token);

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new MemberQuantityPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.ReturnedQuantity, pickup.Quantity - pickup.ReturnedQuantity,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task ReturnQuantityPickupAsync(ReturnQuantityPickupRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var pickup = await db.FindMemberQuantityPickupByIdAsync(request.PickupId, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "未找到该数量提货单。");
                var right = await db.FindMemberQuantityRightByIdAsync(pickup.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联的数量权益。");
                var goods = await db.FindProductByIdAsync(pickup.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联商品。");

                var now = DateTime.UtcNow;
                var retQty = PosMath.RoundHalfUp(request.ReturnQuantity, PosMath.QuantityScale);
                pickup.ApplyReturn(retQty, now);
                right.ReturnQty(retQty, now);

                await db.AddStockAtomicallyAsync(goods.Id, retQty, token);
                var afterStock = PosMath.RoundHalfUp(goods.Stock + retQty, PosMath.QuantityScale);
                await db.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP_RETURN",
                    retQty, afterStock, pickup.PickupNo,
                    string.IsNullOrWhiteSpace(request.Remark) ? "会员数量权益提货退回" : request.Remark,
                    op, goods.AvgCostPrice, PosMath.RoundHalfUp(retQty * goods.AvgCostPrice), now), token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, right.MemberId, "RETURN", retQty, right.RemainingQty,
                    pickup.PickupNo, op, request.Remark ?? $"提货退回 {goods.Name} ×{retQty:0.##}", now), token);

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task CancelQuantityRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var right = await db.FindMemberQuantityRightByIdAsync(rightId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的数量权益。");
            var now = DateTime.UtcNow;
            right.Cancel(reason, now);
            await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                right.Id, right.MemberId, "CANCEL", 0m, right.RemainingQty, null, op, reason ?? "作废数量权益", now), token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<List<MemberQuantityPickupDto>> ListQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberQuantityPickupsAsync(rightId, ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        return list.Select(x => new MemberQuantityPickupDto(
            x.Id, x.PickupNo, x.RightId, x.MemberId,
            members.TryGetValue(x.MemberId, out var mn) ? mn : $"会员#{x.MemberId}",
            x.GoodsId, x.GoodsName, x.GoodsBarcode,
            x.Quantity, x.ReturnedQuantity, x.Quantity - x.ReturnedQuantity,
            x.Status, x.Status == MemberQuantityPickup.StatusReturned ? "已全部退回" : (x.ReturnedQuantity > 0 ? "部分退回" : "已提货"),
            x.OperatorName, x.Remark, x.CreateTime)).ToList();
    }

    // ==================== 6. 会员金额权益 (AMOUNT) ====================

    public async Task<List<MemberAmountRightDto>> ListAmountRightsAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberAmountRightsAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        IEnumerable<MemberAmountRight> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            return new MemberAmountRightDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.PackageId, x.PackageName,
                x.TotalAmount, x.RemainingAmount, x.SalePrice, x.PayAmount,
                x.Status, FormatRightStatus(x.Status), x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.PackageName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> PurchaseAmountRightAsync(PurchaseAmountRightRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            if (!string.IsNullOrWhiteSpace(request.RequestNo))
            {
                var existing = await db.FindMemberAmountRightByRequestNoAsync(request.RequestNo.Trim(), token);
                if (existing is not null)
                {
                    return existing.Id;
                }
            }

            await db.BeginTransactionAsync(token);
            try
            {
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可购买金额权益包。");
                }

                var now = DateTime.UtcNow;
                var right = MemberAmountRight.Create(
                    member.Id, request.BrandId, request.PackageId, request.PackageName,
                    request.TotalAmount, request.SalePrice, request.PayAmount,
                    request.RequestNo, request.Remark, op, now);
                await db.AddMemberAmountRightAsync(right, token);
                await db.SaveChangesAsync(token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PURCHASE", right.TotalAmount, right.RemainingAmount,
                    request.RequestNo, op, request.Remark ?? "办理金额权益包", now), token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return right.Id;
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<MemberAmountPickupDto> PickupAmountRightAsync(PickupAmountRightRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberAmountRightByIdAsync(request.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");

                var qty = PosMath.RoundHalfUp(request.Quantity, PosMath.QuantityScale);
                var goodsAmount = PosMath.RoundHalfUp(request.GoodsAmount);
                if (qty <= 0m || goodsAmount <= 0m)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "提货数量与商品金额必须大于 0。");
                }

                var deductRight = Math.Min(right.RemainingAmount, goodsAmount);
                var makeupPay = PosMath.RoundHalfUp(goodsAmount - deductRight);
                var now = DateTime.UtcNow;

                right.Consume(deductRight, now);

                var stockDeducted = await db.DeductStockAtomicallyAsync(goods.Id, qty, token);
                if (stockDeducted == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（当前 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
                }

                var afterStock = PosMath.RoundHalfUp(goods.Stock - qty, PosMath.QuantityScale);
                var bizDate = DateTime.Now.ToString("yyyyMMdd");
                var seq = await db.NextDocumentSequenceAsync("AP", bizDate, now, token);
                var pickupNo = $"AP{bizDate}{seq:D4}";

                await db.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP",
                    -qty, afterStock, pickupNo,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark,
                    op, goods.AvgCostPrice, PosMath.RoundHalfUp(-qty * goods.AvgCostPrice), now), token);

                var pickup = MemberAmountPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, goodsAmount, deductRight, makeupPay,
                    makeupPay > 0m ? (request.MakeupPayMethod ?? "CASH") : null,
                    op, request.Remark, now);
                await db.AddMemberAmountPickupAsync(pickup, token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PICKUP", -deductRight, right.RemainingAmount,
                    pickupNo, op, $"提货 {goods.Name}（扣权益¥{deductRight:0.00}，补差¥{makeupPay:0.00}）", now), token);

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new MemberAmountPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.GoodsAmount, pickup.DeductedRightAmount,
                    pickup.MakeupPayAmount, pickup.MakeupPayMethod,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>AMOUNT 提货单仅支持整单退回，重复退回返回 RefundRepeat (POS_REFUND_REPEAT)。</summary>
    public async Task RefundAmountPickupAsync(long pickupId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var pickup = await db.FindMemberAmountPickupByIdAsync(pickupId, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "未找到该金额权益提货单。");
                var right = await db.FindMemberAmountRightByIdAsync(pickup.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联的金额权益包。");
                var goods = await db.FindProductByIdAsync(pickup.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联商品。");

                var now = DateTime.UtcNow;
                pickup.MarkFullRefunded(reason, now); // 重复退回抛 RefundRepeat
                right.RestoreAmount(pickup.DeductedRightAmount, now);

                await db.AddStockAtomicallyAsync(goods.Id, pickup.Quantity, token);
                var afterStock = PosMath.RoundHalfUp(goods.Stock + pickup.Quantity, PosMath.QuantityScale);
                await db.AddStockLogAsync(StockLog.Create(
                    goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP_RETURN",
                    pickup.Quantity, afterStock, pickup.PickupNo,
                    string.IsNullOrWhiteSpace(reason) ? "金额权益提货整单退回" : reason,
                    op, goods.AvgCostPrice, PosMath.RoundHalfUp(pickup.Quantity * goods.AvgCostPrice), now), token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, right.MemberId, "REFUND", pickup.DeductedRightAmount, right.RemainingAmount,
                    pickup.PickupNo, op, reason ?? $"金额权益提货整单退回（返还¥{pickup.DeductedRightAmount:0.00}）", now), token);

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task CancelAmountRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var right = await db.FindMemberAmountRightByIdAsync(rightId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
            var now = DateTime.UtcNow;
            right.Cancel(reason, now);
            await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                right.Id, right.MemberId, "CANCEL", 0m, right.RemainingAmount, null, op, reason ?? "作废金额权益包", now), token);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<List<MemberAmountPickupDto>> ListAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberAmountPickupsAsync(rightId, ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        return list.Select(x => new MemberAmountPickupDto(
            x.Id, x.PickupNo, x.RightId, x.MemberId,
            members.TryGetValue(x.MemberId, out var mn) ? mn : $"会员#{x.MemberId}",
            x.GoodsId, x.GoodsName, x.GoodsBarcode,
            x.Quantity, x.GoodsAmount, x.DeductedRightAmount, x.MakeupPayAmount, x.MakeupPayMethod,
            x.Status, x.Status == MemberAmountPickup.StatusRefunded ? "已全额退回" : "已提货",
            x.OperatorName, x.Remark, x.CreateTime)).ToList();
    }

    // ==================== 7. 会员目标升级计划 (TARGET) ====================

    public async Task<List<MemberTargetPlanDto>> ListTargetPlansAsync(string? keyword = null, long? memberId = null, long? brandId = null, string? status = null, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var list = await db.ListMemberTargetPlansAsync(ct);
        var members = (await db.ListMembersAsync(ct)).ToDictionary(x => x.Id);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct)).ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        IEnumerable<MemberTargetPlan> q = list;
        if (memberId.HasValue && memberId.Value > 0) q = q.Where(x => x.MemberId == memberId.Value);
        if (brandId.HasValue && brandId.Value > 0) q = q.Where(x => x.BrandId == brandId.Value);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim().ToUpperInvariant());

        var rows = q.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Select(x =>
        {
            members.TryGetValue(x.MemberId, out var m);
            var bName = brands.TryGetValue(x.BrandId, out var bn) ? bn : $"品牌#{x.BrandId}";
            var lName = levels.TryGetValue(x.UpgradeLevelCode, out var ln) ? ln : x.UpgradeLevelCode;
            var pct = x.TargetAmount > 0m ? Math.Min(100m, PosMath.RoundHalfUp(x.CurrentAmount / x.TargetAmount * 100m, 1)) : 0m;
            return new MemberTargetPlanDto(
                x.Id, x.MemberId, m?.Name ?? $"会员#{x.MemberId}", m?.Phone ?? string.Empty,
                x.BrandId, bName, x.TierId, x.PlanName,
                x.TargetAmount, x.CurrentAmount, pct,
                x.UpgradeLevelCode, lName, x.Status, FormatTargetStatus(x.Status),
                x.AchievedTime, x.Remark, x.OperatorName, x.CreateTime);
        }).ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.BrandName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.PlanName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.UpgradeLevelName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return rows;
    }

    public async Task<long> CreateTargetPlanAsync(CreateTargetPlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var member = await db.FindMemberByIdAsync(request.MemberId, token)
                ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");
            if (member.Deleted)
            {
                throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可开通升级计划。");
            }

            var now = DateTime.UtcNow;
            var plan = MemberTargetPlan.Create(
                member.Id, request.BrandId, request.TierId, request.PlanName,
                request.TargetAmount, request.UpgradeLevelCode, request.Remark, op, now);
            await db.AddMemberTargetPlanAsync(plan, token);
            await db.SaveChangesAsync(token);
            return plan.Id;
        }, ct);
    }

    public async Task<TargetContributionResult> RecordTargetContributionAsync(RecordTargetContributionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var plan = await db.FindMemberTargetPlanByIdAsync(request.PlanId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的目标升级计划。");
                var brand = await db.FindProductBrandByIdAsync(plan.BrandId, token);

                var now = DateTime.UtcNow;
                var justAchieved = plan.AddContribution(request.DeltaAmount, now);

                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, plan.MemberId, request.DeltaAmount, plan.CurrentAmount,
                    request.RefOrderNo, op, request.Remark ?? "累计消费进度", now), token);

                if (justAchieved)
                {
                    // 自动晋升会员品牌等级（与 MemberBrandLevel 一致，brand 列存储品牌 ID 字符串）
                    var brandKey = plan.BrandId.ToString();
                    var existingLevels = await db.ListMemberBrandLevelsByMemberAsync(plan.MemberId, token);
                    var matched = existingLevels.FirstOrDefault(x =>
                        string.Equals(x.Brand, brandKey, StringComparison.OrdinalIgnoreCase) ||
                        (brand is not null && string.Equals(x.Brand, brand.Name, StringComparison.OrdinalIgnoreCase)));
                    if (matched is not null)
                    {
                        matched.UpdateLevel(plan.UpgradeLevelCode, now);
                    }
                    else
                    {
                        await db.AddMemberBrandLevelAsync(MemberBrandLevel.Create(plan.MemberId, brandKey, plan.UpgradeLevelCode, now), token);
                    }
                }

                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new TargetContributionResult(
                    plan.Id, plan.CurrentAmount, plan.TargetAmount,
                    justAchieved, justAchieved ? plan.UpgradeLevelCode : null, plan.Status);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task CancelTargetPlanAsync(long planId, string? reason, CancellationToken ct = default)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            var plan = await db.FindMemberTargetPlanByIdAsync(planId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的目标升级计划。");
            plan.Cancel(reason, DateTime.UtcNow);
            await db.SaveChangesAsync(token);
        }, ct);
    }

    private static string FormatRechargeType(string type, decimal amount) => (type, amount < 0m) switch
    {
        (RechargeOrder.TypeBalance, false) => "余额充值",
        (RechargeOrder.TypeBalance, true) => "余额负数扣减",
        (RechargeOrder.TypeCoupon, false) => "直充会员券",
        (RechargeOrder.TypeCoupon, true) => "会员券负数扣减",
        (RechargeOrder.TypeVoucher, false) => "发放满减券",
        (RechargeOrder.TypeVoucher, true) => "满减券负数扣减",
        _ => type
    };

    private static string FormatRightStatus(string status) => status switch
    {
        "ACTIVE" => "使用中",
        "EXHAUSTED" => "已用完",
        "CANCELLED" => "已作废",
        _ => status
    };

    private static string FormatTargetStatus(string status) => status switch
    {
        "ACTIVE" => "进行中",
        "ACHIEVED" => "已达标晋升",
        "CANCELLED" => "已作废",
        _ => status
    };
}
