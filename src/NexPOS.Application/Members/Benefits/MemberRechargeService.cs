using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Pos;
using NexPOS.Application.Shared;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using static NexPOS.Application.Members.Benefits.BenefitServiceSupport;

namespace NexPOS.Application.Members.Benefits;

/// <summary>会员充值、负数扣减（D-036）、精准红冲（D-05）与满减券规则辅助子服务。</summary>
internal sealed class MemberRechargeService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;

    // ==================== 1. 满减券规则辅助 ====================

    public async Task<List<CouponRuleDto>> ListCouponRulesAsync(bool onlyEnabled = false, CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberEdit, PermissionCatalog.PosCashier);
        ArgumentNullException.ThrowIfNull(request);
        var type = (request.Type ?? string.Empty).Trim().ToUpperInvariant();
        if (type is not (RechargeOrder.TypeBalance or RechargeOrder.TypeCoupon or RechargeOrder.TypeVoucher))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "充值类型仅支持 BALANCE / COUPON / VOUCHER。");
        }

        var operatorName = ResolveOperator(_session, request.OperatorName);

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
                var localNow = DateTime.Now;
                var bizDate = localNow.ToString("yyyyMMdd");
                var seq = await db.NextDocumentSequenceAsync("RC", bizDate, now, token);
                var orderNo = NexPOS.Domain.Pos.DocumentSequence.ComposeOrderNo("RC", localNow, seq);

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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier);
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

        var op = ResolveOperator(_session, operatorName);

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

}