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
    string? OperatorName);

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
    string? OperatorName);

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
