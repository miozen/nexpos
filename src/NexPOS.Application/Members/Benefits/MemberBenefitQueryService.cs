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

/// <summary>会员权益工作区总览、收银升级计划选项、办理流水与单据直查子服务。</summary>
internal sealed class MemberBenefitQueryService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession session,
    MemberQuantityRightService quantityRights,
    MemberAmountRightService amountRights,
    MemberTargetPlanService targetPlans)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator = writeCoordinator;
    private readonly CurrentUserSession _session = session;
    private readonly MemberQuantityRightService _quantityRights = quantityRights;
    private readonly MemberAmountRightService _amountRights = amountRights;
    private readonly MemberTargetPlanService _targetPlans = targetPlans;

    // ==================== 8. 混合收银台升级计划选项 / 工作区总览 / 通用办理流水与单据直查（V1.0.14 P0） ====================

    /// <summary>混合收银台查询会员在指定品牌下的进行中升级计划（1:1 对齐 V1.0.14 target-plan-options）。</summary>
    public async Task<List<CheckoutTargetPlanOptionDto>> ListCheckoutTargetPlanOptionsAsync(
        long memberId,
        IReadOnlyCollection<long> brandIds,
        CancellationToken ct = default)
    {
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var member = await db.FindMemberByIdAsync(memberId, ct)
            ?? throw new BusinessException(BizErrorCode.MemberNotFound, "未找到指定会员。");

        var qtyRights = await _quantityRights.ListQuantityRightsAsync(null, memberId, null, null, ct);
        var amtRights = await _amountRights.ListAmountRightsAsync(null, memberId, null, null, ct);
        var targetPlans = await _targetPlans.ListTargetPlansAsync(null, memberId, null, null, ct);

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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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
        EnsureAnyPermission(_session, PermissionCatalog.MemberView, PermissionCatalog.PosCashier, PermissionCatalog.OrderList);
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

}