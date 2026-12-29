namespace NexPOS.Application.Members;

public sealed record MemberRechargeRequest(
    long MemberId,
    string Type, // BALANCE / COUPON / VOUCHER
    decimal Amount, // BALANCE: 余额变动(可正可负); COUPON: 会员券变动(可正可负); VOUCHER: 忽略(使用 Quantity)
    decimal GiftCoupon = 0m, // BALANCE 正向充值时可选赠送会员券
    decimal? RealAmount = null, // 实收金额（正向充值默认=Amount，负数扣减固定=0）
    long? RuleId = null, // VOUCHER 满减券规则 ID
    int Quantity = 0, // VOUCHER 发放/扣减张数（可正可负，D-036）
    string? Remark = null,
    string? OperatorName = null);

public sealed record MemberRechargeResult(
    string OrderNo,
    long MemberId,
    string MemberName,
    string Type,
    decimal Amount,
    decimal GiftCoupon,
    decimal RealAmount,
    decimal AfterBalance,
    decimal AfterCoupon,
    int AfterUnusedVoucherCount,
    DateTime CreateTime);

public sealed record RechargeOrderAuditDto(
    long Id,
    string OrderNo,
    long MemberId,
    string MemberName,
    string MemberPhone,
    string Type,
    string TypeText,
    decimal Amount,
    decimal GiftCoupon,
    decimal RealAmount,
    string Status,
    string StatusText,
    string? Remark,
    DateTime CreateTime,
    int VoucherIssuedCount,
    int VoucherUnusedCount,
    int VoucherUsedCount,
    bool CanVoid,
    string? VoidBlockReason);

public sealed record CouponRuleDto(
    long Id,
    string Name,
    decimal ThresholdAmount,
    decimal DiscountAmount,
    int ValidDays,
    bool Enabled,
    string? Remark)
{
    public string DisplayText => $"{Name}（满¥{ThresholdAmount:0.##}减¥{DiscountAmount:0.##}）";
}

public sealed record BrandBenefitTierDto(
    long Id,
    long BrandId,
    string BrandName,
    string BenefitType,
    string BenefitTypeText,
    string Name,
    decimal TargetQuantity,
    decimal TargetAmount,
    decimal SalePrice,
    string? UpgradeLevelCode,
    string UpgradeLevelName,
    bool Enabled,
    int SortOrder,
    string? Remark,
    DateTime UpdateTime);

public sealed record SaveBenefitTierRequest(
    long? Id,
    long BrandId,
    string BenefitType,
    string Name,
    decimal TargetQuantity,
    decimal TargetAmount,
    decimal SalePrice,
    string? UpgradeLevelCode,
    bool Enabled,
    int SortOrder,
    string? Remark);

public sealed record BrandAmountPackageDto(
    long Id,
    long BrandId,
    string BrandName,
    string Name,
    decimal FaceAmount,
    decimal SalePrice,
    bool Enabled,
    int SortOrder,
    string? Remark,
    DateTime UpdateTime);

public sealed record SaveAmountPackageRequest(
    long? Id,
    long BrandId,
    string Name,
    decimal FaceAmount,
    decimal SalePrice,
    bool Enabled,
    int SortOrder,
    string? Remark);

public sealed record MemberQuantityRightDto(
    long Id,
    long MemberId,
    string MemberName,
    string MemberPhone,
    long BrandId,
    string BrandName,
    long? TierId,
    string TierName,
    long? GoodsId,
    string GoodsName,
    decimal TotalQty,
    decimal RemainingQty,
    decimal SalePrice,
    decimal PayAmount,
    string Status,
    string StatusText,
    string? Remark,
    string OperatorName,
    DateTime CreateTime);

public sealed record PurchaseQuantityRightRequest(
    long MemberId,
    long BrandId,
    long? TierId,
    string TierName,
    long? GoodsId,
    decimal TotalQty,
    decimal SalePrice,
    decimal PayAmount,
    string? RequestNo,
    string? Remark,
    string? OperatorName);

public sealed record PickupQuantityRightRequest(
    long RightId,
    long GoodsId,
    decimal Quantity,
    string? Remark,
    string? OperatorName);

public sealed record ReturnQuantityPickupRequest(
    long PickupId,
    decimal ReturnQuantity,
    string? Remark,
    string? OperatorName);

public sealed record MemberQuantityPickupDto(
    long Id,
    string PickupNo,
    long RightId,
    long MemberId,
    string MemberName,
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    decimal Quantity,
    decimal ReturnedQuantity,
    decimal ReturnableQuantity,
    string Status,
    string StatusText,
    string OperatorName,
    string? Remark,
    DateTime CreateTime);

public sealed record MemberAmountRightDto(
    long Id,
    long MemberId,
    string MemberName,
    string MemberPhone,
    long BrandId,
    string BrandName,
    long? PackageId,
    string PackageName,
    decimal TotalAmount,
    decimal RemainingAmount,
    decimal SalePrice,
    decimal PayAmount,
    string Status,
    string StatusText,
    string? Remark,
    string OperatorName,
    DateTime CreateTime);

public sealed record PurchaseAmountRightRequest(
    long MemberId,
    long BrandId,
    long? PackageId,
    string PackageName,
    decimal TotalAmount,
    decimal SalePrice,
    decimal PayAmount,
    string? RequestNo,
    string? Remark,
    string? OperatorName,
    IReadOnlyList<NexPOS.Application.Pos.PaymentRequest>? Payments = null);

public sealed record PickupAmountRightRequest(
    long RightId,
    long GoodsId,
    decimal Quantity,
    decimal GoodsAmount,
    string? MakeupPayMethod,
    string? Remark,
    string? OperatorName);

public sealed record MemberAmountPickupDto(
    long Id,
    string PickupNo,
    long RightId,
    long MemberId,
    string MemberName,
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    decimal Quantity,
    decimal GoodsAmount,
    decimal DeductedRightAmount,
    decimal MakeupPayAmount,
    string? MakeupPayMethod,
    string Status,
    string StatusText,
    string OperatorName,
    string? Remark,
    DateTime CreateTime);

public sealed record MemberTargetPlanDto(
    long Id,
    long MemberId,
    string MemberName,
    string MemberPhone,
    long BrandId,
    string BrandName,
    long? TierId,
    string PlanName,
    decimal TargetAmount,
    decimal CurrentAmount,
    decimal ProgressPercent,
    string UpgradeLevelCode,
    string UpgradeLevelName,
    string Status,
    string StatusText,
    DateTime? AchievedTime,
    string? Remark,
    string OperatorName,
    DateTime CreateTime);

public sealed record CreateTargetPlanRequest(
    long MemberId,
    long BrandId,
    long? TierId,
    string PlanName,
    decimal TargetAmount,
    string UpgradeLevelCode,
    string? Remark,
    string? OperatorName,
    decimal InitialProgress = 0m);

public sealed record RecordTargetContributionRequest(
    long PlanId,
    decimal DeltaAmount,
    string? RefOrderNo,
    string? Remark,
    string? OperatorName);

public sealed record TargetContributionResult(
    long PlanId,
    decimal CurrentAmount,
    decimal TargetAmount,
    bool Upgraded,
    string? UpgradedLevelCode,
    string Status);

/// <summary>混合收银台候选升级计划（1:1 对齐 V1.0.14 targetPlanOptions）。</summary>
public sealed record CheckoutTargetPlanOptionDto(
    long PlanId,
    long BrandId,
    string BrandName,
    string TargetTierName,
    decimal CurrentAmount,
    decimal TargetAmount,
    string UpgradeLevelCode,
    string UpgradeLevelName);

/// <summary>三类权益通用办理流水行（1:1 对齐 V1.0.14 BenefitOperationHistory.vue）。</summary>
public sealed record BenefitOperationHistoryItemDto(
    DateTime CreateTime,
    string SubjectName,
    string ActionCode,
    string ActionName,
    decimal Delta,
    decimal AfterValue,
    string Unit,
    string? ReferenceNo,
    string DetailTarget, // ORDER / QUANTITY_PICKUP / AMOUNT_PICKUP / AMOUNT_RECEIPT / TARGET_RECEIPT / ""
    string OperatorName,
    string? Remark);

public sealed record BenefitPickupReceiptLineDto(
    string GoodsName,
    string GoodsBarcode,
    decimal Quantity,
    decimal ReturnedQuantity,
    string StatusText);

/// <summary>会员提货单直查详情（QUANTITY_PICKUP / AMOUNT_PICKUP）。</summary>
public sealed record BenefitPickupReceiptDto(
    string PickupKind, // QUANTITY / AMOUNT
    string PickupNo,
    DateTime PickupTime,
    string MemberName,
    string MemberPhone,
    string OperatorName,
    string StatusText,
    decimal? GoodsAmount,
    decimal? RightDeductAmount,
    decimal? SupplementAmount,
    string? SupplementPayMethodText,
    string? Remark,
    IReadOnlyList<BenefitPickupReceiptLineDto> Lines);

public sealed record BenefitReceiptPaymentDto(
    string PayMethodCode,
    string PayMethodName,
    string? PayTag,
    string PayTagText,
    decimal Amount);

/// <summary>会员权益凭证直查详情（AMOUNT_RECEIPT / TARGET_RECEIPT）。</summary>
public sealed record BenefitReceiptDetailDto(
    string ReceiptKind, // AMOUNT / TARGET
    string ReceiptNo,
    string StatusText,
    string ReceiptTypeCode,
    string ReceiptTypeText,
    DateTime CreateTime,
    string MemberName,
    string MemberPhone,
    decimal TotalAmount,
    decimal RightDeductAmount,
    decimal SupplementAmount,
    string? Reason,
    string OperatorName,
    IReadOnlyList<BenefitReceiptPaymentDto> Payments);

/// <summary>前后台统一会员权益工作区首页总览（1:1 对齐 V1.0.14 MemberBenefitWorkspace.vue）。</summary>
public sealed record MemberBenefitWorkspaceOverviewDto(
    long MemberId,
    string MemberName,
    string MemberPhone,
    decimal MemberBalance,
    decimal MemberCoupon,
    int QuantityRightCount,
    decimal AmountRemainingTotal,
    int TargetPlanCount,
    IReadOnlyList<MemberQuantityRightDto> QuantityRights,
    IReadOnlyList<MemberAmountRightDto> AmountRights,
    IReadOnlyList<MemberTargetPlanDto> TargetPlans);

// ==================== P1 多品寄存提货 / 权益包同品牌多品提货预览与批量确认 ====================

public sealed record QuantityPickupLineInput(long RightId, decimal Quantity);

public sealed record QuantityPickupPreviewLineDto(
    long RightId,
    long GoodsId,
    string GoodsName,
    decimal GrantedQuantity,
    decimal PickedQuantity,
    decimal PickupQuantity,
    decimal RemainingAfterPickup,
    decimal CurrentStock);

public sealed record QuantityPickupPreviewDto(IReadOnlyList<QuantityPickupPreviewLineDto> Lines);

public sealed record BatchPickupQuantityRequest(
    long MemberId,
    IReadOnlyList<QuantityPickupLineInput> Lines,
    string? Remark = null,
    string? OperatorName = null);

public sealed record BatchPickupQuantityResult(
    string PickupNo,
    IReadOnlyList<MemberQuantityPickupDto> Lines);

public sealed record AmountPickupLineInput(long GoodsId, decimal Quantity);

public sealed record AmountPickupPreviewLineDto(
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineAmount,
    decimal CurrentStock);

public sealed record AmountPickupPreviewDto(
    long AmountRightId,
    decimal GoodsAmount,
    decimal RightDeductAmount,
    decimal SupplementAmount,
    decimal RemainingAmountAfter,
    IReadOnlyList<AmountPickupPreviewLineDto> Lines);

public sealed record BatchPickupAmountRequest(
    long MemberId,
    long AmountRightId,
    IReadOnlyList<AmountPickupLineInput> Lines,
    IReadOnlyList<NexPOS.Application.Pos.PaymentRequest>? Payments = null,
    string? Remark = null,
    string? OperatorName = null);

public sealed record BatchPickupAmountResult(
    string PickupNo,
    decimal GoodsAmount,
    decimal RightDeductAmount,
    decimal SupplementAmount,
    decimal RemainingAmountAfter,
    IReadOnlyList<MemberAmountPickupDto> Lines);
