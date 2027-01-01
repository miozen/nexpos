using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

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

    private void EnsureAnyPermission(params string[] perms)
    {
        _session.EnsureAuthenticated();

        if (_session.Current!.IsAdmin || perms.Any(_session.HasPermission))
        {
            return;
        }

        throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有执行该操作的权限。");
    }

    // ==================== 1. 满减券规则辅助 ====================

    public async Task<List<CouponRuleDto>> ListCouponRulesAsync(bool onlyEnabled = false, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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
                        // STAB-26: 停用的满减券规则禁止继续发放
                        if (!rule.Enabled)
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, $"满减券规则【{rule.Name}】已停用，无法发放。");
                        }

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
                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier);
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
        // DEF-016: Application 层权限校验
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "充值单号不能为空。");
        }

        // DEF-018: 对齐旧版强制红冲原因非空
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "红冲原因不能为空。");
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
                // DEF-018: 拦截已删除/已合并会员
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "会员已删除或已合并，不可执行充值红冲。");
                }

                var now = DateTime.UtcNow;
                var voidNote = $"【充值撤销】{reason.Trim()}";

                if (order.Type == RechargeOrder.TypeBalance)
                {
                    member.ApplyBalanceDelta(-order.Amount, op, now);
                    // DEF-017: 统一使用旧版 REVERSAL 流水操作码
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "BALANCE", "REVERSAL", -order.Amount, member.Balance,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);

                    if (order.GiftCoupon > 0m)
                    {
                        member.ApplyCouponDelta(-order.GiftCoupon, op, now);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone,
                            "COUPON", "REVERSAL", -order.GiftCoupon, member.Coupon,
                            $"红冲收回赠券（{order.OrderNo}）", op, now, order.OrderNo, null), token);
                    }
                }
                else if (order.Type == RechargeOrder.TypeCoupon)
                {
                    // DEF-017: 兼容 V1.0.14 历史迁移 COUPON 单（amount 存实收现金，gift_coupon 存发放券面额）
                    var couponToDeduct = order.GiftCoupon > 0m ? order.GiftCoupon : order.Amount;
                    member.ApplyCouponDelta(-couponToDeduct, op, now);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone,
                        "COUPON", "REVERSAL", -couponToDeduct, member.Coupon,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);
                }
                else if (order.Type == RechargeOrder.TypeVoucher)
                {
                    // D-05 精准红冲：按 source_order_no 仅收回本单发放且未使用的满减券
                    var coupons = await db.ListMemberCouponsBySourceOrderNoAsync(order.OrderNo, token);
                    if (coupons.Count == 0)
                    {
                        throw new BusinessException(BizErrorCode.StateConflict, "未找到该单对应的满减券发放记录（历史迁移单据不含单号追溯），请改用「负数扣减」收回对应规则未用券。");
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
                        "VOUCHER", "REVERSAL", -coupons.Count, afterUnused,
                        voidNote, op, now, order.OrderNo, -order.RealAmount), token);
                }

                order.MarkVoid(reason);
                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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
                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行提货。");
                }
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");
                // L-03: 强校验数量权益与提货商品/品牌一致性，防止跨商品或跨品牌提货
                if (right.GoodsId is > 0 && goods.Id != right.GoodsId.Value)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"提货商品【{goods.Name}】与数量权益绑定商品不一致。");
                }
                if (right.BrandId > 0 && goods.BrandId != right.BrandId)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"提货商品【{goods.Name}】不属于该数量权益所属品牌。");
                }
                // L-12: 拦截已下架/停用商品提货
                EnsureGoodsActiveForPickup(goods);

                var now = DateTime.UtcNow;
                var qty = PosMath.RoundHalfUp(request.Quantity, PosMath.QuantityScale);
                right.Pickup(qty, now);

                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("QP", localNow.ToString("yyyyMMdd"), now, token);
                var pickupNo = DocumentSequence.ComposeOrderNo("QP", localNow, seq);

                // DEF-019: 统一写入 MP- 库存单据并展开组合套餐子品
                var mpDocNo = $"MP-{pickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员数量权益提货（{member.Name}）" : request.Remark, now);
                var (mpQty, mpCost) = await DeductBenefitPickupStockAsync(
                    db, mpDocNo, pickupNo, goods, qty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员数量权益提货（{member.Name}）" : request.Remark, now, token);
                mpDoc.SetTotals(mpQty, -mpCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                var pickup = MemberQuantityPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, op, request.Remark, now);
                await db.AddMemberQuantityPickupAsync(pickup, token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, member.Id, "PICKUP", -qty, right.RemainingQty,
                    pickupNo, op, $"提货 {goods.Name} ×{qty:0.##}", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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

                // DEF-019: 统一写入 MPR- 退回单据并展开组合套餐子品回库（使用单据序列避免超 32 字符与同单多次退回冲突）
                var localNow = DateTime.Now;
                var retSeq = await db.NextDocumentSequenceAsync("MPR", localNow.ToString("yyyyMMdd"), now, token);
                var retDocNo = DocumentSequence.ComposeOrderNo("MPR", localNow, retSeq);
                var retDoc = InventoryDoc.Create(retDocNo, "MEMBER_PICKUP_RETURN", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? "会员数量权益提货退回" : request.Remark, now);
                var (retDocQty, retDocCost) = await RestoreBenefitPickupStockAsync(
                    db, retDocNo, pickup.PickupNo, goods, retQty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? "会员数量权益提货退回" : request.Remark, now, token);
                retDoc.SetTotals(retDocQty, retDocCost, now);
                await db.AddInventoryDocAsync(retDoc, token);

                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, right.MemberId, "RETURN", retQty, right.RemainingQty,
                    pickup.PickupNo, op, request.Remark ?? $"提货退回 {goods.Name} ×{retQty:0.##}", now), token);

                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberQuantityRightByIdAsync(rightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的数量权益。");
                var now = DateTime.UtcNow;
                right.Cancel(reason, now);
                await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                    right.Id, right.MemberId, "CANCEL", 0m, right.RemainingQty, null, op, reason ?? "作废数量权益", now), token);
                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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

    public async Task<List<MemberQuantityPickupDto>> ListQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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
                var localNow = DateTime.Now;
                var receiptNo = string.IsNullOrWhiteSpace(request.RequestNo)
                    ? DocumentSequence.ComposeOrderNo("AR", localNow, await db.NextDocumentSequenceAsync("AR", localNow.ToString("yyyyMMdd"), now, token))
                    : request.RequestNo.Trim();

                string? paymentsJson = null;
                if (request.Payments is { Count: > 0 })
                {
                    var norm = PaymentNormalizer.Normalize(
                        request.Payments.Select(p => new PaymentNormalizer.PaymentInput
                        {
                            PayMethodCode = p.PayMethodCode,
                            PayTag = p.PayTag,
                            OriginalAmount = p.Amount
                        }).ToList(),
                        PosMath.RoundHalfUp(request.PayAmount),
                        requireMemberForAsset: true);

                    var balancePaid = norm.Payments
                        .Where(x => x.PayMethodCode == PaymentMethod.Balance)
                        .Sum(x => x.NetAmount);
                    if (balancePaid > 0m)
                    {
                        var affected = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -balancePaid, token);
                        if (affected == 0)
                        {
                            throw new BusinessException(BizErrorCode.InsufficientBalance, "会员余额不足以支付该权益包。");
                        }

                        var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                        await db.AddMemberTransactionAsync(
                            MemberTransaction.Create(member.Id, MemberTransaction.TypeConsume, balancePaid, balAfter,
                                receiptNo, $"购买金额权益包【{request.PackageName}】", now), token);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balAfter, $"购买金额权益包【{request.PackageName}】", op, now, receiptNo, 0m), token);
                    }

                    paymentsJson = JsonSerializer.Serialize(norm.Payments.Select(p => new StoredBenefitPayment(
                        p.PayMethodCode, p.PayMethodName, p.PayTag, p.NetAmount)).ToList());
                }

                var right = MemberAmountRight.Create(
                    member.Id, request.BrandId, request.PackageId, request.PackageName,
                    request.TotalAmount, request.SalePrice, request.PayAmount,
                    receiptNo, request.Remark, op, now, paymentsJson);
                await db.AddMemberAmountRightAsync(right, token);
                await db.SaveChangesAsync(token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PURCHASE", right.TotalAmount, right.RemainingAmount,
                    receiptNo, op, request.Remark ?? "办理金额权益包", now), token);
                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.MemberNotFound, "关联会员已删除或已合并，禁止提货。");
                }
                var goods = await db.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到提货商品。");
                EnsureGoodsActiveForPickup(goods);
                if (right.BrandId > 0 && goods.BrandId != right.BrandId)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】不属于该权益包所属品牌。");
                }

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

                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("AP", localNow.ToString("yyyyMMdd"), now, token);
                var pickupNo = DocumentSequence.ComposeOrderNo("AP", localNow, seq);

                // STAB-14: 若补差采用会员余额支付，必须原子扣减余额并写流水，杜绝退回时凭空造余额！
                var effectiveMakeupMethod = makeupPay > 0m ? (request.MakeupPayMethod ?? "CASH") : null;
                if (makeupPay > 0m && string.Equals(effectiveMakeupMethod, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                {
                    var balRows = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -makeupPay, token);
                    if (balRows == 0)
                    {
                        throw new BusinessException(BizErrorCode.InsufficientBalance, $"会员余额不足以支付补差 ¥{makeupPay:0.00}。");
                    }

                    var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                    await db.AddMemberTransactionAsync(MemberTransaction.Create(
                        member.Id, MemberTransaction.TypeConsume, makeupPay, balAfter,
                        pickupNo, $"金额权益提货补差（{goods.Name}）", now), token);
                    await db.AddMemberLogAsync(MemberLog.Create(
                        member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                        -makeupPay, balAfter, $"金额权益提货余额补差（{pickupNo}）",
                        op, now, pickupNo, 0m), token);
                }

                // DEF-019: 写入 MP- 库存单据并展开套餐子品
                var mpDocNo = $"MP-{pickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now);
                var (mpQty, mpCost) = await DeductBenefitPickupStockAsync(
                    db, mpDocNo, pickupNo, goods, qty, op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now, token);
                mpDoc.SetTotals(mpQty, -mpCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                var pickup = MemberAmountPickup.Create(
                    pickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                    qty, goodsAmount, deductRight, makeupPay,
                    effectiveMakeupMethod,
                    op, request.Remark, now);
                await db.AddMemberAmountPickupAsync(pickup, token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PICKUP", -deductRight, right.RemainingAmount,
                    pickupNo, op, $"提货 {goods.Name}（扣权益¥{deductRight:0.00}，补差¥{makeupPay:0.00}）", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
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

    /// <summary>DEF-019 / DEF-020: AMOUNT 提货单整单退回（按整张提货单号原子回滚全部明细、权益抵扣、补差余额及库存单据 MPR-）。</summary>
    public async Task RefundAmountPickupAsync(long pickupId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var anchor = await db.FindMemberAmountPickupByIdAsync(pickupId, token)
                    ?? throw new BusinessException(BizErrorCode.RefundNotFound, "未找到该金额权益提货单。");
                var basePickupNo = ExtractBasePickupNo(anchor.PickupNo);
                var batchPickups = await db.ListMemberAmountPickupsByBatchNoAsync(basePickupNo, token);
                if (batchPickups.Count == 0)
                {
                    batchPickups = [anchor];
                }

                var right = await db.FindMemberAmountRightByIdAsync(anchor.RightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联的金额权益包。");
                var member = await db.FindMemberByIdAsync(right.MemberId, token);

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                // L-12: 使用独立文档序列号生成 MPR 单据号，避免复用旧提货单号发生唯一索引冲突
                var mprSeq = await db.NextDocumentSequenceAsync("MPR", localNow.ToString("yyyyMMdd"), now, token);
                var returnDocNo = DocumentSequence.ComposeOrderNo("MPR", localNow, mprSeq);
                var returnDoc = InventoryDoc.Create(returnDocNo, "MEMBER_PICKUP_RETURN", op,
                    string.IsNullOrWhiteSpace(reason) ? $"金额权益提货整单退回({basePickupNo})" : reason, now);
                decimal totalDocCost = 0m;
                int totalDocQty = 0;
                decimal totalRightRestore = 0m;
                var trackedBatch = new List<MemberAmountPickup>(batchPickups.Count);

                foreach (var item in batchPickups)
                {
                    var tracked = item.Id == anchor.Id ? anchor : await db.FindMemberAmountPickupByIdAsync(item.Id, token);
                    if (tracked is null) continue;
                    tracked.MarkFullRefunded(reason, now); // 重复退回抛 RefundRepeat
                    trackedBatch.Add(tracked);
                    totalRightRestore = PosMath.RoundHalfUp(totalRightRestore + tracked.DeductedRightAmount);

                    var goods = await db.FindProductByIdAsync(tracked.GoodsId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到关联商品。");
                    var (lineQty, lineCost) = await RestoreBenefitPickupStockAsync(
                        db, returnDocNo, basePickupNo, goods, tracked.Quantity, op,
                        string.IsNullOrWhiteSpace(reason) ? "金额权益提货整单退回" : reason, now, token);
                    totalDocQty += lineQty;
                    totalDocCost = PosMath.RoundHalfUp(totalDocCost + lineCost);
                }

                // DEF-020: 按整批提货单去重解析补差余额支付（多品批次仅首行存整单 PaymentsJson，禁止逐行重复累加）
                decimal balanceRefund = 0m;
                var batchPaymentsJson = trackedBatch.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.PaymentsJson))?.PaymentsJson;
                if (!string.IsNullOrWhiteSpace(batchPaymentsJson))
                {
                    try
                    {
                        var pays = JsonSerializer.Deserialize<List<StoredBenefitPayment>>(batchPaymentsJson);
                        if (pays is not null)
                        {
                            balanceRefund = PosMath.RoundHalfUp(pays
                                .Where(p => string.Equals(p.PayMethodCode, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                                .Sum(p => p.Amount));
                        }
                    }
                    catch { /* ignore malformed json */ }
                }
                else
                {
                    foreach (var tracked in trackedBatch)
                    {
                        if (tracked.MakeupPayAmount > 0m && string.Equals(tracked.MakeupPayMethod, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                        {
                            balanceRefund = PosMath.RoundHalfUp(balanceRefund + tracked.MakeupPayAmount);
                        }
                    }
                }

                returnDoc.SetTotals(totalDocQty, totalDocCost, now);
                await db.AddInventoryDocAsync(returnDoc, token);

                if (totalRightRestore > 0m)
                {
                    right.RestoreAmount(totalRightRestore, now);
                }

                // DEF-020: 退回提货时扣除的会员余额补差资金
                if (balanceRefund > 0m)
                {
                    await db.AdjustMemberBalanceAtomicallyAsync(right.MemberId, balanceRefund, token);
                    var balAfter = await db.GetMemberBalanceAsync(right.MemberId, token);
                    await db.AddMemberTransactionAsync(MemberTransaction.Create(
                        right.MemberId, MemberTransaction.TypeRefund, balanceRefund, balAfter,
                        basePickupNo, "金额权益提货整单退回返还余额补差", now), token);
                    if (member is not null)
                    {
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "REFUND",
                            balanceRefund, balAfter, $"金额权益提货整单退回（{basePickupNo}）返还补差余额",
                            op, now, basePickupNo, 0m), token);
                    }
                }

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, right.MemberId, "REFUND", totalRightRestore, right.RemainingAmount,
                    basePickupNo, op, reason ?? $"金额权益提货整单退回（返还权益¥{totalRightRestore:0.00}，返还余额¥{balanceRefund:0.00}）", now), token);

                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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

    private static string ExtractBasePickupNo(string pickupNo)
    {
        var dash = pickupNo.LastIndexOf('-');
        return dash > 0 && int.TryParse(pickupNo[(dash + 1)..], out _) ? pickupNo[..dash] : pickupNo;
    }

    private static void EnsureGoodsActiveForPickup(Domain.Goods.Product goods)
    {
        if (string.Equals(goods.Status, Domain.Goods.Product.StatusUnShelve, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(goods.Status, Domain.Goods.Product.StatusDisabled, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】已下架或停用，不可提货。");
        }
    }

    /// <summary>DEF-019 / STAB-21 / L-04: 统一会员权益提货扣库（实时回查扣后库存防 EF 缓存脏读 + 套餐主品成本置零避免双重计入）。</summary>
    private static async Task<(int Qty, decimal Cost)> DeductBenefitPickupStockAsync(
        IPersistenceSession db, string docNo, string pickupNo, Domain.Goods.Product goods, decimal qty,
        string op, string remark, DateTime utcNow, CancellationToken ct)
    {
        var deducted = await db.DeductStockAtomicallyAsync(goods.Id, qty, ct);
        if (deducted == 0)
        {
            throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（需提货 {qty:0.##}）。");
        }

        // STAB-21: ExecuteUpdateAsync 绕过 EF ChangeTracker，必须通过 AsNoTracking 读库获取真实扣后库存
        var latestMain = (await db.FindProductsByIdsAsync([goods.Id], ct)).FirstOrDefault();
        var afterStock = latestMain?.Stock ?? PosMath.RoundHalfUp(goods.Stock - qty, PosMath.QuantityScale);
        var preStock = PosMath.RoundHalfUp(afterStock + qty, PosMath.QuantityScale);
        var intQty = Math.Max(1, (int)Math.Truncate(qty));
        // L-04: 套餐主品仅扣配额，成本按 0 记账，真实成本由套餐子品逐一计入，与普通收银保持一致
        var cost = goods.IsCombo ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
        await db.AddStockLogAsync(StockLog.Create(
            goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP",
            -qty, afterStock, pickupNo, remark, op, cost, PosMath.RoundHalfUp(-qty * cost), utcNow), ct);
        await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
            docNo, goods.Id, goods.Name, goods.Barcode, -intQty, cost, (long)preStock, (long)afterStock, utcNow), ct);

        var totalQty = intQty;
        var totalCost = PosMath.RoundHalfUp(cost * qty);

        if (goods.IsCombo)
        {
            var combos = await db.ListCombosByGoodsIdAsync(goods.Id, ct);
            if (combos.Count == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐商品【{goods.Name}】未配置子商品，无法提货。");
            }
            foreach (var combo in combos)
            {
                var sub = await db.FindProductByIdAsync(combo.SubGoodsId, ct)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"套餐子商品不存在：{combo.SubGoodsId}");
                var subQty = PosMath.RoundHalfUp(qty * combo.SubGoodsQty, PosMath.QuantityScale);
                var subDed = await db.DeductStockAtomicallyAsync(sub.Id, subQty, ct);
                if (subDed == 0)
                {
                    throw new BusinessException(BizErrorCode.InsufficientStock, $"套餐子商品【{sub.Name}】库存不足。");
                }
                var latestSub = (await db.FindProductsByIdsAsync([sub.Id], ct)).FirstOrDefault();
                var subAfter = latestSub?.Stock ?? PosMath.RoundHalfUp(sub.Stock - subQty, PosMath.QuantityScale);
                var subPre = PosMath.RoundHalfUp(subAfter + subQty, PosMath.QuantityScale);
                var subCost = sub.AvgCostPrice > 0m ? sub.AvgCostPrice : sub.PurchasePrice;
                var subInt = Math.Max(1, (int)Math.Truncate(subQty));
                await db.AddStockLogAsync(StockLog.Create(
                    sub.Id, sub.Name, sub.Barcode, "MEMBER_PICKUP",
                    -subQty, subAfter, pickupNo, $"{remark}（套餐子品）", op, subCost, PosMath.RoundHalfUp(-subQty * subCost), utcNow), ct);
                await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, sub.Id, sub.Name, sub.Barcode, -subInt, subCost, (long)subPre, (long)subAfter, utcNow), ct);
                totalQty += subInt;
                totalCost = PosMath.RoundHalfUp(totalCost + subCost * subQty);
            }
        }

        return (totalQty, totalCost);
    }

    /// <summary>DEF-019 / STAB-21 / L-04: 统一会员权益提货退货回库（实时回查回库后库存 + 套餐主品成本置零避免双重计入）。</summary>
    private static async Task<(int Qty, decimal Cost)> RestoreBenefitPickupStockAsync(
        IPersistenceSession db, string docNo, string pickupNo, Domain.Goods.Product goods, decimal qty,
        string op, string remark, DateTime utcNow, CancellationToken ct)
    {
        await db.AddStockAtomicallyAsync(goods.Id, qty, ct);
        var latestMain = (await db.FindProductsByIdsAsync([goods.Id], ct)).FirstOrDefault();
        var afterStock = latestMain?.Stock ?? PosMath.RoundHalfUp(goods.Stock + qty, PosMath.QuantityScale);
        var preStock = Math.Max(0m, PosMath.RoundHalfUp(afterStock - qty, PosMath.QuantityScale));
        var intQty = Math.Max(1, (int)Math.Truncate(qty));
        // L-04: 套餐主品仅回补配额，成本按 0 记账，真实成本由套餐子品逐一计入
        var cost = goods.IsCombo ? 0m : (goods.AvgCostPrice > 0m ? goods.AvgCostPrice : goods.PurchasePrice);
        await db.AddStockLogAsync(StockLog.Create(
            goods.Id, goods.Name, goods.Barcode, "MEMBER_PICKUP_RETURN",
            qty, afterStock, pickupNo, remark, op, cost, PosMath.RoundHalfUp(qty * cost), utcNow), ct);
        await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
            docNo, goods.Id, goods.Name, goods.Barcode, intQty, cost, (long)preStock, (long)afterStock, utcNow), ct);

        var totalQty = intQty;
        var totalCost = PosMath.RoundHalfUp(cost * qty);

        if (goods.IsCombo)
        {
            var combos = await db.ListCombosByGoodsIdAsync(goods.Id, ct);
            foreach (var combo in combos)
            {
                var sub = await db.FindProductByIdAsync(combo.SubGoodsId, ct);
                if (sub is null) continue;
                var subQty = PosMath.RoundHalfUp(qty * combo.SubGoodsQty, PosMath.QuantityScale);
                await db.AddStockAtomicallyAsync(sub.Id, subQty, ct);
                var latestSub = (await db.FindProductsByIdsAsync([sub.Id], ct)).FirstOrDefault();
                var subAfter = latestSub?.Stock ?? PosMath.RoundHalfUp(sub.Stock + subQty, PosMath.QuantityScale);
                var subPre = Math.Max(0m, PosMath.RoundHalfUp(subAfter - subQty, PosMath.QuantityScale));
                var subCost = sub.AvgCostPrice > 0m ? sub.AvgCostPrice : sub.PurchasePrice;
                var subInt = Math.Max(1, (int)Math.Truncate(subQty));
                await db.AddStockLogAsync(StockLog.Create(
                    sub.Id, sub.Name, sub.Barcode, "MEMBER_PICKUP_RETURN",
                    subQty, subAfter, pickupNo, $"{remark}（套餐子品）", op, subCost, PosMath.RoundHalfUp(subQty * subCost), utcNow), ct);
                await db.AddInventoryDocItemAsync(InventoryDocItem.Create(
                    docNo, sub.Id, sub.Name, sub.Barcode, subInt, subCost, (long)subPre, (long)subAfter, utcNow), ct);
                totalQty += subInt;
                totalCost = PosMath.RoundHalfUp(totalCost + subCost * subQty);
            }
        }

        return (totalQty, totalCost);
    }

    public async Task CancelAmountRightAsync(long rightId, string? reason, string? operatorName = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit);
        var op = ResolveOperator(operatorName);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var right = await db.FindMemberAmountRightByIdAsync(rightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var now = DateTime.UtcNow;
                right.Cancel(reason, now);
                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, right.MemberId, "CANCEL", 0m, right.RemainingAmount, null, op, reason ?? "作废金额权益包", now), token);
                await db.MarkCloudSyncOutboxAsync(right.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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

    public async Task<List<MemberAmountPickupDto>> ListAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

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
                    throw new BusinessException(BizErrorCode.StateConflict, "已删除会员不可开通升级计划。");
                }

                var now = DateTime.UtcNow;
                var plan = MemberTargetPlan.Create(
                    member.Id, request.BrandId, request.TierId, request.PlanName,
                    request.TargetAmount, request.UpgradeLevelCode, request.Remark, op, now,
                    initialProgress: request.InitialProgress);
                await db.AddMemberTargetPlanAsync(plan, token);
                await db.SaveChangesAsync(token);

                var remark = string.IsNullOrWhiteSpace(request.Remark)
                    ? (request.InitialProgress > 0m ? $"建立升级计划（初始进度 ¥{request.InitialProgress:0.00}）" : "建立会员升级计划")
                    : request.Remark.Trim();
                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, member.Id, request.InitialProgress, plan.CurrentAmount, null, op,
                    remark, now, MemberTargetProgressLog.ActionCreate), token);

                if (plan.Status == MemberTargetPlan.StatusAchieved)
                {
                    await MemberTierPromotionHelper.ActivateTierIfHigherAsync(
                        db, member.Id, plan.BrandId, plan.UpgradeLevelCode, now, token);
                }

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);
                return plan.Id;
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public async Task<TargetContributionResult> RecordTargetContributionAsync(RecordTargetContributionRequest request, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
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

                var now = DateTime.UtcNow;
                var justAchieved = plan.AddContribution(request.DeltaAmount, now);
                var localNow = DateTime.Now;
                var refNo = string.IsNullOrWhiteSpace(request.RefOrderNo)
                    ? DocumentSequence.ComposeOrderNo("MTR", localNow, await db.NextDocumentSequenceAsync("MTR", localNow.ToString("yyyyMMdd"), now, token))
                    : request.RefOrderNo.Trim();

                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, plan.MemberId, request.DeltaAmount, plan.CurrentAmount,
                    refNo, op, request.Remark ?? "累计消费进度", now,
                    MemberTargetProgressLog.ActionManualAdjust), token);

                var promoted = false;
                if (justAchieved)
                {
                    // 1:1 复刻等级只升不降守卫
                    promoted = await MemberTierPromotionHelper.ActivateTierIfHigherAsync(
                        db, plan.MemberId, plan.BrandId, plan.UpgradeLevelCode, now, token);
                }

                await db.MarkCloudSyncOutboxAsync(plan.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                return new TargetContributionResult(
                    plan.Id, plan.CurrentAmount, plan.TargetAmount,
                    promoted, promoted ? plan.UpgradeLevelCode : null, plan.Status);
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
        _session.EnsurePermission(PermissionCatalog.MemberEdit);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请填写取消原因。");
        }

        var op = ResolveOperator(null);
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var plan = await db.FindMemberTargetPlanByIdAsync(planId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的目标升级计划。");

                // 1:1 复刻 V1.0.14 取消守卫：仅无后续销售、补差或豁免流水的进行中计划可以取消
                var logs = await db.ListMemberTargetProgressLogsAsync(planId, token);
                var hasSubsequentFlow = logs.Any(l =>
                    string.Equals(l.Action, MemberTargetProgressLog.ActionSaleContribution, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionSupplement, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionWaiver, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(l.Action, MemberTargetProgressLog.ActionManualAdjust, StringComparison.OrdinalIgnoreCase));
                if (hasSubsequentFlow)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该升级计划已存在后续销售、补差或豁免流水，禁止取消。");
                }

                var now = DateTime.UtcNow;
                plan.Cancel(reason, now);
                await db.AddMemberTargetProgressLogAsync(MemberTargetProgressLog.Create(
                    plan.Id, plan.MemberId, 0m, plan.CurrentAmount, null, op,
                    reason.Trim(),
                    now, MemberTargetProgressLog.ActionCancel), token);
                await db.MarkCloudSyncOutboxAsync(plan.MemberId, CloudMemberSyncOutbox.OpUpsert, now, token);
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

    // ==================== 7.5 P1 一单多品数量提货预览/批量提货 & 权益包同品牌多品提货预览/批量提货 ====================

    /// <summary>1:1 复刻 V1.0.14 /pos/deferred-quantity/pickup-preview：预览一单多品提货明细与提货后剩余。</summary>
    public async Task<QuantityPickupPreviewDto> PreviewQuantityPickupAsync(
        long memberId,
        IReadOnlyList<QuantityPickupLineInput> lines,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (memberId <= 0 || lines is null || lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项提货数量。");
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var previewLines = new List<QuantityPickupPreviewLineDto>(lines.Count);

        foreach (var line in lines)
        {
            var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
            if (qty <= 0m) continue;

            var right = await db.FindMemberQuantityRightByIdAsync(line.RightId, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到寄存权益 #{line.RightId}。");
            if (right.MemberId != memberId)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "寄存权益与当前会员不匹配。");
            }
            if (right.Status != MemberQuantityRight.StatusActive)
            {
                throw new BusinessException(BizErrorCode.StateConflict, $"寄存权益【{right.TierName}】当前状态不可提货。");
            }
            if (qty > right.RemainingQty)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{right.TierName}】提货数量超过剩余件数（剩余 {right.RemainingQty:0.##}）。");
            }

            var goodsId = right.GoodsId ?? 0L;
            var goods = goodsId > 0 ? await db.FindProductByIdAsync(goodsId, ct) : null;
            if (goods is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"寄存项【{right.TierName}】未关联具体商品，请使用行内「提货」指定商品。");
            }
            if (goods.Stock < qty)
            {
                throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】当前实体库存不足（库存 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
            }

            var picked = PosMath.RoundHalfUp(right.TotalQty - right.RemainingQty, PosMath.QuantityScale);
            var remainingAfter = PosMath.RoundHalfUp(right.RemainingQty - qty, PosMath.QuantityScale);
            previewLines.Add(new QuantityPickupPreviewLineDto(
                right.Id, goods.Id, goods.Name,
                right.TotalQty, picked, qty, remainingAfter, goods.Stock));
        }

        if (previewLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项大于 0 的提货数量。");
        }

        return new QuantityPickupPreviewDto(previewLines);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/deferred-quantity/pickup：同事务批量扣减寄存权益与实体库存，生成统一提货单号。</summary>
    public async Task<BatchPickupQuantityResult> BatchPickupQuantityRightsAsync(
        BatchPickupQuantityRequest request,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var validLines = (request.Lines ?? []).Where(l => l.Quantity > 0m).ToList();
        if (request.MemberId <= 0 || validLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少填写一项提货数量。");
        }

        var op = ResolveOperator(request.OperatorName);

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
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行批量提货。");
                }
                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("QP", localNow.ToString("yyyyMMdd"), now, token);
                var batchPickupNo = DocumentSequence.ComposeOrderNo("QP", localNow, seq);

                var mpDocNo = $"MP-{batchPickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员商品寄存批量提货（{member.Name}）" : request.Remark, now);
                int mpTotalQty = 0;
                decimal mpTotalCost = 0m;

                var createdPickups = new List<MemberQuantityPickup>(validLines.Count);
                for (var i = 0; i < validLines.Count; i++)
                {
                    var line = validLines[i];
                    var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
                    var right = await db.FindMemberQuantityRightByIdAsync(line.RightId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到寄存权益 #{line.RightId}。");
                    if (right.MemberId != request.MemberId)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "寄存权益与当前会员不匹配。");
                    }

                    var goodsId = right.GoodsId ?? 0L;
                    var goods = goodsId > 0 ? await db.FindProductByIdAsync(goodsId, token) : null;
                    if (goods is null)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, $"寄存项【{right.TierName}】未关联具体商品。");
                    }
                    EnsureGoodsActiveForPickup(goods);

                    right.Pickup(qty, now);
                    var rowPickupNo = validLines.Count == 1 ? batchPickupNo : $"{batchPickupNo}-{i + 1}";
                    var (lQty, lCost) = await DeductBenefitPickupStockAsync(
                        db, mpDocNo, batchPickupNo, goods, qty, op,
                        string.IsNullOrWhiteSpace(request.Remark) ? $"会员商品寄存批量提货（{member.Name}）" : request.Remark, now, token);
                    mpTotalQty += lQty;
                    mpTotalCost = PosMath.RoundHalfUp(mpTotalCost + lCost);

                    var pickup = MemberQuantityPickup.Create(
                        rowPickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                        qty, op, request.Remark, now);
                    await db.AddMemberQuantityPickupAsync(pickup, token);
                    createdPickups.Add(pickup);

                    await db.AddMemberQuantityRightLogAsync(MemberQuantityRightLog.Create(
                        right.Id, member.Id, "PICKUP", -qty, right.RemainingQty,
                        batchPickupNo, op, $"提货 {goods.Name} ×{qty:0.##}", now), token);
                }

                mpDoc.SetTotals(mpTotalQty, -mpTotalCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                var results = createdPickups.Select(pickup => new MemberQuantityPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, 0m, pickup.Quantity,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime)).ToList();

                return new BatchPickupQuantityResult(batchPickupNo, results);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/amount-package/pickup-preview：选包 + 同品牌多品提货金额预览。</summary>
    public async Task<AmountPickupPreviewDto> PreviewAmountPickupAsync(
        long memberId,
        long amountRightId,
        IReadOnlyList<AmountPickupLineInput> lines,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        return await BuildAmountPickupPreviewAsync(db, memberId, amountRightId, lines, ct);
    }

    /// <summary>1:1 复刻 V1.0.14 /pos/amount-package/pickup：同品牌多品原子出库 + 权益抵扣 + 补差组合支付。</summary>
    public async Task<BatchPickupAmountResult> BatchPickupAmountRightAsync(
        BatchPickupAmountRequest request,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var op = ResolveOperator(request.OperatorName);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _sessionFactory.CreateSessionAsync(token);
            await db.BeginTransactionAsync(token);
            try
            {
                var preview = await BuildAmountPickupPreviewAsync(db, request.MemberId, request.AmountRightId, request.Lines, token);
                var right = await db.FindMemberAmountRightByIdAsync(request.AmountRightId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的金额权益包。");
                var member = await db.FindMemberByIdAsync(request.MemberId, token)
                    ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到关联会员。");
                if (member.Deleted)
                {
                    throw new BusinessException(BizErrorCode.StateConflict, "该会员已被删除或合并，禁止执行批量提货。");
                }

                var now = DateTime.UtcNow;
                var localNow = DateTime.Now;
                var seq = await db.NextDocumentSequenceAsync("AP", localNow.ToString("yyyyMMdd"), now, token);
                var batchPickupNo = DocumentSequence.ComposeOrderNo("AP", localNow, seq);

                string? paymentsJson = null;
                string? primaryPayMethod = null;
                if (preview.SupplementAmount > 0m)
                {
                    if (request.Payments is null || request.Payments.Count == 0)
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, $"本次提货需补差 ¥{preview.SupplementAmount:0.00}，请录入支付明细。");
                    }

                    var norm = PaymentNormalizer.Normalize(
                        request.Payments.Select(p => new PaymentNormalizer.PaymentInput
                        {
                            PayMethodCode = p.PayMethodCode,
                            PayTag = p.PayTag,
                            OriginalAmount = p.Amount
                        }).ToList(),
                        preview.SupplementAmount,
                        requireMemberForAsset: true);

                    primaryPayMethod = norm.Payments.FirstOrDefault()?.PayMethodCode;
                    paymentsJson = JsonSerializer.Serialize(norm.Payments.Select(p => new StoredBenefitPayment(
                        p.PayMethodCode, p.PayMethodName, p.PayTag, p.NetAmount)).ToList());

                    var balancePaid = norm.Payments
                        .Where(x => x.PayMethodCode == PaymentMethod.Balance)
                        .Sum(x => x.NetAmount);
                    if (balancePaid > 0m)
                    {
                        var affected = await db.AdjustMemberBalanceAtomicallyAsync(member.Id, -balancePaid, token);
                        if (affected == 0)
                        {
                            throw new BusinessException(BizErrorCode.InsufficientBalance, "会员余额不足以支付补差金额。");
                        }

                        var balAfter = await db.GetMemberBalanceAsync(member.Id, token);
                        await db.AddMemberTransactionAsync(
                            MemberTransaction.Create(member.Id, MemberTransaction.TypeConsume, balancePaid, balAfter,
                                batchPickupNo, "金额权益提货余额补差", now), token);
                        await db.AddMemberLogAsync(MemberLog.Create(
                            member.Id, member.Name, member.Phone, "BALANCE", "CONSUME",
                            -balancePaid, balAfter, $"金额权益提货补差（{batchPickupNo}）", op, now, batchPickupNo, 0m), token);
                    }
                }

                if (preview.RightDeductAmount > 0m)
                {
                    right.Consume(preview.RightDeductAmount, now);
                }

                var mpDocNo = $"MP-{batchPickupNo}";
                var mpDoc = InventoryDoc.Create(mpDocNo, "MEMBER_PICKUP", op,
                    string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now);
                int mpTotalQty = 0;
                decimal mpTotalCost = 0m;

                var remainingDeductToAllocate = preview.RightDeductAmount;
                var createdPickups = new List<MemberAmountPickup>(preview.Lines.Count);
                for (var i = 0; i < preview.Lines.Count; i++)
                {
                    var line = preview.Lines[i];
                    var goods = await db.FindProductByIdAsync(line.GoodsId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到商品 #{line.GoodsId}。");
                    EnsureGoodsActiveForPickup(goods);
                    var (lQty, lCost) = await DeductBenefitPickupStockAsync(
                        db, mpDocNo, batchPickupNo, goods, line.Quantity, op,
                        string.IsNullOrWhiteSpace(request.Remark) ? $"会员金额权益提货（{member.Name}）" : request.Remark, now, token);
                    mpTotalQty += lQty;
                    mpTotalCost = PosMath.RoundHalfUp(mpTotalCost + lCost);

                    var lineDeduct = Math.Min(remainingDeductToAllocate, line.LineAmount);
                    remainingDeductToAllocate = PosMath.RoundHalfUp(remainingDeductToAllocate - lineDeduct);
                    var lineMakeup = PosMath.RoundHalfUp(line.LineAmount - lineDeduct);
                    var rowPickupNo = preview.Lines.Count == 1 ? batchPickupNo : $"{batchPickupNo}-{i + 1}";

                    var pickup = MemberAmountPickup.Create(
                        rowPickupNo, right.Id, member.Id, goods.Id, goods.Name, goods.Barcode,
                        line.Quantity, line.LineAmount, lineDeduct, lineMakeup,
                        lineMakeup > 0m ? primaryPayMethod : null,
                        op, request.Remark, now,
                        i == 0 ? paymentsJson : null);
                    await db.AddMemberAmountPickupAsync(pickup, token);
                    createdPickups.Add(pickup);
                }

                mpDoc.SetTotals(mpTotalQty, -mpTotalCost, now);
                await db.AddInventoryDocAsync(mpDoc, token);

                await db.AddMemberAmountRightLogAsync(MemberAmountRightLog.Create(
                    right.Id, member.Id, "PICKUP", -preview.RightDeductAmount, right.RemainingAmount,
                    batchPickupNo, op,
                    $"提货 {preview.Lines.Count} 项商品（扣权益¥{preview.RightDeductAmount:0.00}，补差¥{preview.SupplementAmount:0.00}）", now), token);

                await db.MarkCloudSyncOutboxAsync(member.Id, CloudMemberSyncOutbox.OpUpsert, now, token);
                await db.SaveChangesAsync(token);
                await db.CommitAsync(token);

                var results = createdPickups.Select(pickup => new MemberAmountPickupDto(
                    pickup.Id, pickup.PickupNo, pickup.RightId, pickup.MemberId, member.Name,
                    pickup.GoodsId, pickup.GoodsName, pickup.GoodsBarcode,
                    pickup.Quantity, pickup.GoodsAmount, pickup.DeductedRightAmount,
                    pickup.MakeupPayAmount, pickup.MakeupPayMethod,
                    pickup.Status, "已提货", pickup.OperatorName, pickup.Remark, pickup.CreateTime)).ToList();

                return new BatchPickupAmountResult(
                    batchPickupNo, preview.GoodsAmount, preview.RightDeductAmount,
                    preview.SupplementAmount, right.RemainingAmount, results);
            }
            catch
            {
                await db.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private static async Task<AmountPickupPreviewDto> BuildAmountPickupPreviewAsync(
        IPersistenceSession db,
        long memberId,
        long amountRightId,
        IReadOnlyList<AmountPickupLineInput> lines,
        CancellationToken ct)
    {
        if (memberId <= 0 || amountRightId <= 0 || lines is null || lines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择权益包并添加至少一件同品牌商品。");
        }

        var right = await db.FindMemberAmountRightByIdAsync(amountRightId, ct)
            ?? throw new BusinessException(BizErrorCode.ValidationFailed, "未找到指定的品牌权益包。");
        if (right.MemberId != memberId)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益包与当前会员不匹配。");
        }
        if (right.Status != MemberAmountRight.StatusActive || right.RemainingAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.StateConflict, "该品牌权益包当前不可使用或余额为 0。");
        }

        // 获取会员在该品牌的等级价（如有配置则按品牌等级价，否则按零售价）
        var memberLevels = await db.ListMemberBrandLevelsByMemberAsync(memberId, ct);
        var brandLevelCode = memberLevels
            .FirstOrDefault(x => string.Equals(x.Brand, right.BrandId.ToString(), StringComparison.OrdinalIgnoreCase))
            ?.LevelCode;
        var allSkuPrices = !string.IsNullOrWhiteSpace(brandLevelCode)
            ? await db.ListSkuLevelPricesAsync(ct)
            : [];

        var previewLines = new List<AmountPickupPreviewLineDto>(lines.Count);
        decimal goodsAmount = 0m;
        foreach (var line in lines)
        {
            var qty = PosMath.RoundHalfUp(line.Quantity, PosMath.QuantityScale);
            if (qty <= 0m) continue;

            var goods = await db.FindProductByIdAsync(line.GoodsId, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到商品 #{line.GoodsId}。");
            if (right.BrandId > 0 && goods.BrandId != right.BrandId)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"商品【{goods.Name}】不属于所选权益包品牌，不可使用该权益包提货。");
            }
            if (goods.Stock < qty)
            {
                throw new BusinessException(BizErrorCode.InsufficientStock, $"商品【{goods.Name}】库存不足（当前 {goods.Stock:0.##}，需提货 {qty:0.##}）。");
            }

            var unitPrice = goods.SalePrice;
            if (!string.IsNullOrWhiteSpace(brandLevelCode))
            {
                var lp = allSkuPrices.FirstOrDefault(x => x.SkuId == goods.Id &&
                    string.Equals(x.LevelCode, brandLevelCode, StringComparison.OrdinalIgnoreCase));
                if (lp is not null && lp.MemberPrice > 0m && lp.MemberPrice <= goods.SalePrice)
                {
                    unitPrice = lp.MemberPrice;
                }
            }

            var lineAmt = PosMath.RoundHalfUp(unitPrice * qty);
            goodsAmount = PosMath.RoundHalfUp(goodsAmount + lineAmt);
            previewLines.Add(new AmountPickupPreviewLineDto(
                goods.Id, goods.Name, goods.Barcode, qty, unitPrice, lineAmt, goods.Stock));
        }

        if (previewLines.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请至少添加一件大于 0 的提货商品。");
        }

        var rightDeduct = Math.Min(right.RemainingAmount, goodsAmount);
        var supplement = PosMath.RoundHalfUp(Math.Max(0m, goodsAmount - rightDeduct));
        var remainingAfter = PosMath.RoundHalfUp(right.RemainingAmount - rightDeduct);

        return new AmountPickupPreviewDto(
            right.Id, goodsAmount, rightDeduct, supplement, remainingAfter, previewLines);
    }

    private sealed record StoredBenefitPayment(string PayMethodCode, string PayMethodName, string? PayTag, decimal Amount);

    // ==================== 8. 混合收银台升级计划选项 / 工作区总览 / 通用办理流水与单据直查（V1.0.14 P0） ====================

    /// <summary>混合收银台查询会员在指定品牌下的进行中升级计划（1:1 对齐 V1.0.14 target-plan-options）。</summary>
    public async Task<List<CheckoutTargetPlanOptionDto>> ListCheckoutTargetPlanOptionsAsync(
        long memberId,
        IReadOnlyCollection<long> brandIds,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (memberId <= 0 || brandIds is null || brandIds.Count == 0)
        {
            return [];
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var distinctBrands = brandIds.Where(id => id > 0).Distinct().ToList();
        if (distinctBrands.Count == 0)
        {
            return [];
        }

        var plans = await db.ListActiveMemberTargetPlansByMemberAndBrandsAsync(memberId, distinctBrands, ct);
        if (plans.Count == 0)
        {
            return [];
        }

        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct))
            .ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);

        return plans.Select(p =>
        {
            var bName = brands.TryGetValue(p.BrandId, out var bn) ? bn : $"品牌#{p.BrandId}";
            var lName = levels.TryGetValue(p.UpgradeLevelCode, out var ln) ? ln : p.UpgradeLevelCode;
            return new CheckoutTargetPlanOptionDto(
                p.Id, p.BrandId, bName, p.PlanName,
                p.CurrentAmount, p.TargetAmount, p.UpgradeLevelCode, lName);
        }).ToList();
    }

    /// <summary>前后台统一会员权益工作区首页总览（对齐 V1.0.14 MemberBenefitWorkspace.vue）。</summary>
    public async Task<MemberBenefitWorkspaceOverviewDto> GetMemberWorkspaceOverviewAsync(long memberId, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var member = await db.FindMemberByIdAsync(memberId, ct)
            ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");

        var qtyRights = await ListQuantityRightsAsync(null, memberId, null, null, ct);
        var amtRights = await ListAmountRightsAsync(null, memberId, null, null, ct);
        var targetPlans = await ListTargetPlansAsync(null, memberId, null, null, ct);

        var amountRemaining = PosMath.RoundHalfUp(amtRights.Where(x => x.Status == MemberAmountRight.StatusActive).Sum(x => x.RemainingAmount));

        return new MemberBenefitWorkspaceOverviewDto(
            member.Id, member.Name, member.Phone, member.Balance, member.Coupon,
            qtyRights.Count, amountRemaining, targetPlans.Count,
            qtyRights, amtRights, targetPlans);
    }

    /// <summary>三类权益通用办理流水（1:1 对齐 V1.0.14 BenefitOperationHistory.vue，支持 10/20 条切换）。</summary>
    public async Task<List<BenefitOperationHistoryItemDto>> ListOperationHistoryAsync(
        long memberId,
        string benefitType,
        int limit = 10,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (memberId <= 0)
        {
            return [];
        }

        var normalizedType = (benefitType ?? string.Empty).Trim().ToUpperInvariant();
        var take = Math.Clamp(limit, 1, 100);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);

        if (normalizedType == "QUANTITY")
        {
            var logs = await db.ListMemberQuantityRightLogsByMemberAsync(memberId, take, ct);
            var rights = (await db.ListMemberQuantityRightsAsync(ct))
                .Where(x => x.MemberId == memberId)
                .ToDictionary(x => x.Id);

            return logs.Select(log =>
            {
                rights.TryGetValue(log.RightId, out var r);
                var subject = r is null
                    ? $"寄存权益#{log.RightId}"
                    : (!string.IsNullOrWhiteSpace(r.GoodsName) ? r.GoodsName : r.TierName);
                var actionName = log.OperateType switch
                {
                    "PURCHASE" => "办理寄存",
                    "PICKUP" => "权益提货",
                    "RETURN" => "提货退回",
                    "CANCEL" => "作废寄存",
                    _ => log.OperateType
                };
                var detailTarget = log.OperateType switch
                {
                    "PICKUP" or "RETURN" when !string.IsNullOrWhiteSpace(log.RefNo) => "QUANTITY_PICKUP",
                    "PURCHASE" when !string.IsNullOrWhiteSpace(log.RefNo) && (log.RefNo.StartsWith("REQ", StringComparison.OrdinalIgnoreCase) || log.RefNo.StartsWith("QDP", StringComparison.OrdinalIgnoreCase)) => "ORDER",
                    _ => string.Empty
                };

                return new BenefitOperationHistoryItemDto(
                    log.CreateTime, subject, log.OperateType, actionName,
                    log.DeltaQty, log.AfterQty, "件",
                    log.RefNo, detailTarget, log.OperatorName, log.Remark);
            }).ToList();
        }

        if (normalizedType == "AMOUNT")
        {
            var logs = await db.ListMemberAmountRightLogsByMemberAsync(memberId, take, ct);
            var rights = (await db.ListMemberAmountRightsAsync(ct))
                .Where(x => x.MemberId == memberId)
                .ToDictionary(x => x.Id);

            return logs.Select(log =>
            {
                rights.TryGetValue(log.RightId, out var r);
                var subject = r?.PackageName ?? $"权益包#{log.RightId}";
                var actionName = log.OperateType switch
                {
                    "PURCHASE" => "购买权益包",
                    "PICKUP" => "权益提货",
                    "REFUND" => "提货整单退回",
                    "CANCEL" => "作废权益包",
                    _ => log.OperateType
                };
                var refNo = !string.IsNullOrWhiteSpace(log.RefNo)
                    ? log.RefNo
                    : (log.OperateType == "PURCHASE" ? $"AR-{log.RightId}" : null);
                var detailTarget = log.OperateType switch
                {
                    "PICKUP" or "REFUND" when !string.IsNullOrWhiteSpace(refNo) => "AMOUNT_PICKUP",
                    "PURCHASE" when !string.IsNullOrWhiteSpace(refNo) => "AMOUNT_RECEIPT",
                    _ => string.Empty
                };

                return new BenefitOperationHistoryItemDto(
                    log.CreateTime, subject, log.OperateType, actionName,
                    log.DeltaAmount, log.AfterAmount, "元",
                    refNo, detailTarget, log.OperatorName, log.Remark);
            }).ToList();
        }

        if (normalizedType == "TARGET")
        {
            var logs = await db.ListMemberTargetProgressLogsByMemberAsync(memberId, take, ct);
            var plans = (await db.ListMemberTargetPlansAsync(ct))
                .Where(x => x.MemberId == memberId)
                .ToDictionary(x => x.Id);

            return logs.Select(log =>
            {
                plans.TryGetValue(log.PlanId, out var p);
                var subject = p?.PlanName ?? $"升级计划#{log.PlanId}";
                var actionCode = string.IsNullOrWhiteSpace(log.Action)
                    ? MemberTargetProgressLog.ActionSaleContribution
                    : log.Action.Trim().ToUpperInvariant();
                var actionName = actionCode switch
                {
                    MemberTargetProgressLog.ActionSaleContribution => "销售计入进度",
                    MemberTargetProgressLog.ActionRefundReviewRequired => "退款待人工复核",
                    MemberTargetProgressLog.ActionManualAdjust => "手工录入进度",
                    MemberTargetProgressLog.ActionSupplement => "升级补差",
                    MemberTargetProgressLog.ActionWaiver => "升级豁免",
                    MemberTargetProgressLog.ActionCreate => "建立升级计划",
                    MemberTargetProgressLog.ActionCancel => "取消升级计划",
                    _ => actionCode
                };
                var detailTarget = string.Empty;
                if (!string.IsNullOrWhiteSpace(log.RefOrderNo))
                {
                    if (actionCode is MemberTargetProgressLog.ActionSaleContribution or MemberTargetProgressLog.ActionRefundReviewRequired
                        || log.RefOrderNo.StartsWith("REQ", StringComparison.OrdinalIgnoreCase)
                        || log.RefOrderNo.StartsWith("QDP", StringComparison.OrdinalIgnoreCase))
                    {
                        detailTarget = "ORDER";
                    }
                    else
                    {
                        detailTarget = "TARGET_RECEIPT";
                    }
                }

                return new BenefitOperationHistoryItemDto(
                    log.CreateTime, subject, actionCode, actionName,
                    log.DeltaAmount, log.AfterAmount, "元",
                    log.RefOrderNo, detailTarget, log.OperatorName, log.Remark);
            }).ToList();
        }

        return [];
    }

    /// <summary>直查数量权益提货单详情（QUANTITY_PICKUP，支持一单多品聚合展示）。</summary>
    public async Task<BenefitPickupReceiptDto> GetQuantityPickupReceiptAsync(string pickupNo, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (string.IsNullOrWhiteSpace(pickupNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "提货单号不能为空。");
        }

        var trimmed = pickupNo.Trim();
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var pickups = await db.ListMemberQuantityPickupsByBatchNoAsync(trimmed, ct);
        if (pickups.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到提货单：{pickupNo}");
        }

        var head = pickups[0];
        var member = await db.FindMemberByIdAsync(head.MemberId, ct);
        var lines = pickups.Select(p =>
        {
            var st = p.Status == MemberQuantityPickup.StatusReturned
                ? "已全部退回"
                : (p.ReturnedQuantity > 0m ? "部分退回" : "已提货");
            return new BenefitPickupReceiptLineDto(p.GoodsName, p.GoodsBarcode, p.Quantity, p.ReturnedQuantity, st);
        }).ToList();

        var overallStatus = pickups.All(p => p.Status == MemberQuantityPickup.StatusReturned)
            ? "已全部退回"
            : (pickups.Any(p => p.ReturnedQuantity > 0m) ? "部分退回" : "已提货");

        return new BenefitPickupReceiptDto(
            "QUANTITY", trimmed, head.CreateTime,
            member?.Name ?? $"会员#{head.MemberId}", member?.Phone ?? string.Empty,
            head.OperatorName, overallStatus,
            null, null, null, null, head.Remark,
            lines);
    }

    /// <summary>直查金额权益提货单详情（AMOUNT_PICKUP，支持同品牌多品聚合与补差支付字典中文展示）。</summary>
    public async Task<BenefitPickupReceiptDto> GetAmountPickupReceiptAsync(string pickupNo, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (string.IsNullOrWhiteSpace(pickupNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "提货单号不能为空。");
        }

        var trimmed = pickupNo.Trim();
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var pickups = await db.ListMemberAmountPickupsByBatchNoAsync(trimmed, ct);
        if (pickups.Count == 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到金额权益提货单：{pickupNo}");
        }

        var head = pickups[0];
        var member = await db.FindMemberByIdAsync(head.MemberId, ct);
        var dictMap = await LoadPaymentDictMapAsync(db, ct);

        var totalGoodsAmt = PosMath.RoundHalfUp(pickups.Sum(x => x.GoodsAmount));
        var totalDeductAmt = PosMath.RoundHalfUp(pickups.Sum(x => x.DeductedRightAmount));
        var totalMakeupAmt = PosMath.RoundHalfUp(pickups.Sum(x => x.MakeupPayAmount));

        string? payMethodText = null;
        var storedPayJson = pickups.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.PaymentsJson))?.PaymentsJson;
        if (!string.IsNullOrWhiteSpace(storedPayJson))
        {
            var parsed = DeserializePayments(storedPayJson, dictMap);
            if (parsed.Count > 0)
            {
                payMethodText = string.Join(" + ", parsed.Select(p =>
                    p.PayTagText is not null and not "—" ? $"{p.PayMethodName}({p.PayTagText})¥{p.Amount:0.00}" : $"{p.PayMethodName}¥{p.Amount:0.00}"));
            }
        }
        else if (!string.IsNullOrWhiteSpace(head.MakeupPayMethod))
        {
            payMethodText = ResolvePayLabel(dictMap, head.MakeupPayMethod);
        }

        var overallStatus = pickups.All(p => p.Status == MemberAmountPickup.StatusRefunded) ? "已全额退回" : "已提货";
        var lines = pickups.Select(p => new BenefitPickupReceiptLineDto(
            p.GoodsName, p.GoodsBarcode, p.Quantity, 0m,
            p.Status == MemberAmountPickup.StatusRefunded ? "已全额退回" : "已提货")).ToList();

        return new BenefitPickupReceiptDto(
            "AMOUNT", trimmed, head.CreateTime,
            member?.Name ?? $"会员#{head.MemberId}", member?.Phone ?? string.Empty,
            head.OperatorName, overallStatus,
            totalGoodsAmt, totalDeductAmt, totalMakeupAmt, payMethodText, head.Remark,
            lines);
    }

    /// <summary>直查会员权益凭证详情（AMOUNT_RECEIPT / TARGET_RECEIPT，含支付方式与支付渠道字典中文）。</summary>
    public async Task<BenefitReceiptDetailDto> GetBenefitReceiptDetailAsync(string receiptKind, string receiptNo, CancellationToken ct = default)
    {
        EnsureAnyPermission(PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        if (string.IsNullOrWhiteSpace(receiptNo))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "凭证号不能为空。");
        }

        var kind = (receiptKind ?? string.Empty).Trim().ToUpperInvariant();
        var no = receiptNo.Trim();
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var dictMap = await LoadPaymentDictMapAsync(db, ct);

        if (kind == "AMOUNT")
        {
            var right = await db.FindMemberAmountRightByRequestNoAsync(no, ct);
            if (right is null && no.StartsWith("AR-", StringComparison.OrdinalIgnoreCase) && long.TryParse(no[3..], out var rightId))
            {
                right = await db.FindMemberAmountRightByIdAsync(rightId, ct);
            }
            if (right is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到金额权益凭证：{no}");
            }

            var member = await db.FindMemberByIdAsync(right.MemberId, ct);
            var payments = !string.IsNullOrWhiteSpace(right.PaymentsJson)
                ? DeserializePayments(right.PaymentsJson, dictMap)
                : (right.PayAmount > 0m
                    ? [new BenefitReceiptPaymentDto("CASH", ResolvePayLabel(dictMap, "CASH"), null, "—", right.PayAmount)]
                    : new List<BenefitReceiptPaymentDto>());

            return new BenefitReceiptDetailDto(
                "AMOUNT", no, FormatRightStatus(right.Status),
                "AMOUNT_PACKAGE_PURCHASE", "办理金额权益包",
                right.CreateTime,
                member?.Name ?? $"会员#{right.MemberId}", member?.Phone ?? string.Empty,
                right.TotalAmount, 0m, right.PayAmount,
                right.Remark, right.OperatorName, payments);
        }

        // TARGET_RECEIPT
        var targetLogs = await db.ListMemberTargetProgressLogsByRefOrderNoAsync(no, ct);
        var log = targetLogs.FirstOrDefault()
            ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未找到升级计划凭证：{no}");
        var targetMember = await db.FindMemberByIdAsync(log.MemberId, ct);
        var typeCode = string.IsNullOrWhiteSpace(log.Action) ? MemberTargetProgressLog.ActionManualAdjust : log.Action;
        var typeText = typeCode switch
        {
            MemberTargetProgressLog.ActionSupplement => "升级补差",
            MemberTargetProgressLog.ActionWaiver => "升级豁免",
            MemberTargetProgressLog.ActionManualAdjust => "手工录入进度",
            _ => typeCode
        };

        var targetPayments = log.DeltaAmount > 0m && typeCode != MemberTargetProgressLog.ActionWaiver
            ? new List<BenefitReceiptPaymentDto>
            {
                new("CASH", ResolvePayLabel(dictMap, "CASH"), null, "—", log.DeltaAmount)
            }
            : [];

        return new BenefitReceiptDetailDto(
            "TARGET", no, "已完成",
            typeCode, typeText,
            log.CreateTime,
            targetMember?.Name ?? $"会员#{log.MemberId}", targetMember?.Phone ?? string.Empty,
            log.DeltaAmount, 0m, typeCode == MemberTargetProgressLog.ActionWaiver ? 0m : log.DeltaAmount,
            log.Remark, log.OperatorName, targetPayments);
    }

    private static List<BenefitReceiptPaymentDto> DeserializePayments(string json, Dictionary<string, string> dictMap)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<List<StoredBenefitPayment>>(json);
            if (stored is null || stored.Count == 0) return [];
            return stored.Select(p => new BenefitReceiptPaymentDto(
                p.PayMethodCode,
                ResolvePayLabel(dictMap, p.PayMethodCode),
                p.PayTag,
                string.IsNullOrWhiteSpace(p.PayTag) ? "—" : ResolvePayLabel(dictMap, p.PayTag),
                p.Amount)).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static async Task<Dictionary<string, string>> LoadPaymentDictMapAsync(IPersistenceSession db, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var methods = await db.ListSysDictDetailsAsync("pos_payment_method", ct);
        foreach (var d in methods) map[d.Value] = d.CnDesc;
        var tags = await db.ListSysDictDetailsAsync("paySubTag", ct);
        foreach (var d in tags) map[d.Value] = d.CnDesc;
        return map;
    }

    private static string ResolvePayLabel(Dictionary<string, string> dictMap, string code)
    {
        if (dictMap.TryGetValue(code, out var desc) && !string.IsNullOrWhiteSpace(desc))
        {
            return desc;
        }
        return code.ToUpperInvariant() switch
        {
            "CASH" => "现金支付",
            "BALANCE" => "会员余额",
            "AGGREGATE" => "聚合扫码",
            "NONGXIN" => "农信扫码",
            "WECHAT" => "微信支付",
            "ALIPAY" => "支付宝",
            "ABC" => "农行扫码",
            "WEIDIAN" => "微店支付",
            _ => code
        };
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
