using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Members;

/// <summary>满减券规则（旧版 pos_coupon_rule，R3.6 供发券选择，R3.7 扩展完整规则配置）。</summary>
public sealed class CouponRule
{
    public long Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public decimal ThresholdAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public int ValidDays { get; private set; }
    public bool Enabled { get; private set; } = true;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private CouponRule() { }

    public static CouponRule Create(string name, decimal thresholdAmount, decimal discountAmount, int validDays, bool enabled, string? remark, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "满减券名称不能为空且不得超过 64 字。");
        }

        if (discountAmount <= 0m || thresholdAmount < discountAmount)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "满减规则须满足 0 < 减免金额 <= 门槛金额。");
        }

        return new CouponRule
        {
            Name = name.Trim(),
            ThresholdAmount = PosMath.RoundHalfUp(thresholdAmount),
            DiscountAmount = PosMath.RoundHalfUp(discountAmount),
            ValidDays = Math.Max(0, validDays),
            Enabled = enabled,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    public void Update(string name, decimal thresholdAmount, decimal discountAmount, int validDays, bool enabled, string? remark, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "满减券名称不能为空且不得超过 64 字。");
        }

        if (discountAmount <= 0m || thresholdAmount < discountAmount)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "满减规则须满足 0 < 减免金额 <= 门槛金额。");
        }

        Name = name.Trim();
        ThresholdAmount = PosMath.RoundHalfUp(thresholdAmount);
        DiscountAmount = PosMath.RoundHalfUp(discountAmount);
        ValidDays = Math.Max(0, validDays);
        Enabled = enabled;
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        UpdateTime = utcNow;
    }
}

/// <summary>品牌权益档位（QUANTITY 数量权益档位 / TARGET 累计达标升级档位）。</summary>
public sealed class BrandBenefitTier
{
    public const string TypeQuantity = "QUANTITY";
    public const string TypeTarget = "TARGET";

    public long Id { get; private set; }
    public long BrandId { get; private set; }
    public string BenefitType { get; private set; } = TypeQuantity;
    public string Name { get; private set; } = string.Empty;
    public decimal TargetQuantity { get; private set; }
    public decimal TargetAmount { get; private set; }
    public decimal SalePrice { get; private set; }
    public string? UpgradeLevelCode { get; private set; }
    public bool Enabled { get; private set; } = true;
    public int SortOrder { get; private set; }
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private BrandBenefitTier() { }

    public static BrandBenefitTier Create(
        long brandId,
        string benefitType,
        string name,
        decimal targetQuantity,
        decimal targetAmount,
        decimal salePrice,
        string? upgradeLevelCode,
        bool enabled,
        int sortOrder,
        string? remark,
        DateTime utcNow)
    {
        var tier = new BrandBenefitTier { CreateTime = utcNow };
        tier.Update(brandId, benefitType, name, targetQuantity, targetAmount, salePrice, upgradeLevelCode, enabled, sortOrder, remark, utcNow);
        return tier;
    }

    public void Update(
        long brandId,
        string benefitType,
        string name,
        decimal targetQuantity,
        decimal targetAmount,
        decimal salePrice,
        string? upgradeLevelCode,
        bool enabled,
        int sortOrder,
        string? remark,
        DateTime utcNow)
    {
        if (brandId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择所属品牌。");
        }

        var normalizedType = (benefitType ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedType is not (TypeQuantity or TypeTarget))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益档位类型仅支持 QUANTITY 或 TARGET。");
        }

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "档位名称不能为空且不得超过 64 个字符。");
        }

        if (normalizedType == TypeQuantity && targetQuantity <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "数量权益档位包含件数必须大于 0。");
        }

        if (normalizedType == TypeTarget && targetAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "目标升级档位达标金额必须大于 0。");
        }

        if (salePrice < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "档位售价不得为负数。");
        }

        BrandId = brandId;
        BenefitType = normalizedType;
        Name = name.Trim();
        TargetQuantity = PosMath.RoundHalfUp(Math.Max(0m, targetQuantity), PosMath.QuantityScale);
        TargetAmount = PosMath.RoundHalfUp(Math.Max(0m, targetAmount));
        SalePrice = PosMath.RoundHalfUp(salePrice);
        UpgradeLevelCode = string.IsNullOrWhiteSpace(upgradeLevelCode) ? null : upgradeLevelCode.Trim();
        Enabled = enabled;
        SortOrder = sortOrder;
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        UpdateTime = utcNow;
    }
}

/// <summary>品牌金额权益包（AMOUNT 预存金额提货包）。</summary>
public sealed class BrandAmountPackage
{
    public long Id { get; private set; }
    public long BrandId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public decimal FaceAmount { get; private set; }
    public decimal SalePrice { get; private set; }
    public bool Enabled { get; private set; } = true;
    public int SortOrder { get; private set; }
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private BrandAmountPackage() { }

    public static BrandAmountPackage Create(
        long brandId,
        string name,
        decimal faceAmount,
        decimal salePrice,
        bool enabled,
        int sortOrder,
        string? remark,
        DateTime utcNow)
    {
        var pkg = new BrandAmountPackage { CreateTime = utcNow };
        pkg.Update(brandId, name, faceAmount, salePrice, enabled, sortOrder, remark, utcNow);
        return pkg;
    }

    public void Update(
        long brandId,
        string name,
        decimal faceAmount,
        decimal salePrice,
        bool enabled,
        int sortOrder,
        string? remark,
        DateTime utcNow)
    {
        if (brandId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择所属品牌。");
        }

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益包名称不能为空且不得超过 64 个字符。");
        }

        if (faceAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益包面额必须大于 0。");
        }

        if (salePrice < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "权益包售价不得为负数。");
        }

        BrandId = brandId;
        Name = name.Trim();
        FaceAmount = PosMath.RoundHalfUp(faceAmount);
        SalePrice = PosMath.RoundHalfUp(salePrice);
        Enabled = enabled;
        SortOrder = sortOrder;
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        UpdateTime = utcNow;
    }
}

public sealed class MemberQuantityRightLog
{
    public long Id { get; private set; }
    public long RightId { get; private set; }
    public long MemberId { get; private set; }
    public string OperateType { get; private set; } = string.Empty;
    public decimal DeltaQty { get; private set; }
    public decimal AfterQty { get; private set; }
    public string? RefNo { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }

    private MemberQuantityRightLog() { }

    public static MemberQuantityRightLog Create(long rightId, long memberId, string operateType, decimal deltaQty, decimal afterQty, string? refNo, string operatorName, string? remark, DateTime utcNow) => new()
    {
        RightId = rightId,
        MemberId = memberId,
        OperateType = operateType.Trim().ToUpperInvariant(),
        DeltaQty = PosMath.RoundHalfUp(deltaQty, PosMath.QuantityScale),
        AfterQty = PosMath.RoundHalfUp(afterQty, PosMath.QuantityScale),
        RefNo = string.IsNullOrWhiteSpace(refNo) ? null : refNo.Trim(),
        OperatorName = operatorName ?? string.Empty,
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
        CreateTime = utcNow
    };
}

public sealed class MemberQuantityPickup
{
    public const string StatusCompleted = "COMPLETED";
    public const string StatusReturned = "RETURNED";

    public long Id { get; private set; }
    public string PickupNo { get; private set; } = string.Empty;
    public long RightId { get; private set; }
    public long MemberId { get; private set; }
    public long GoodsId { get; private set; }
    public string GoodsName { get; private set; } = string.Empty;
    public string GoodsBarcode { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal ReturnedQuantity { get; private set; }
    public string Status { get; private set; } = StatusCompleted;
    public string OperatorName { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberQuantityPickup() { }

    public static MemberQuantityPickup Create(string pickupNo, long rightId, long memberId, long goodsId, string goodsName, string goodsBarcode, decimal quantity, string operatorName, string? remark, DateTime utcNow) => new()
    {
        PickupNo = pickupNo.Trim(),
        RightId = rightId,
        MemberId = memberId,
        GoodsId = goodsId,
        GoodsName = goodsName.Trim(),
        GoodsBarcode = goodsBarcode.Trim(),
        Quantity = PosMath.RoundHalfUp(quantity, PosMath.QuantityScale),
        ReturnedQuantity = 0m,
        Status = StatusCompleted,
        OperatorName = operatorName ?? string.Empty,
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
        CreateTime = utcNow,
        UpdateTime = utcNow
    };

    public void ApplyReturn(decimal returnQty, DateTime utcNow)
    {
        var rounded = PosMath.RoundHalfUp(returnQty, PosMath.QuantityScale);
        if (rounded <= 0m || ReturnedQuantity + rounded > Quantity)
        {
            throw new BusinessException(BizErrorCode.RefundQtyInvalid, $"退回数量超过本次提货可退数量（可退 {Quantity - ReturnedQuantity:0.##}）。");
        }

        ReturnedQuantity = PosMath.RoundHalfUp(ReturnedQuantity + rounded, PosMath.QuantityScale);
        if (ReturnedQuantity >= Quantity)
        {
            Status = StatusReturned;
        }
        UpdateTime = utcNow;
    }
}

public sealed class MemberAmountRightLog
{
    public long Id { get; private set; }
    public long RightId { get; private set; }
    public long MemberId { get; private set; }
    public string OperateType { get; private set; } = string.Empty;
    public decimal DeltaAmount { get; private set; }
    public decimal AfterAmount { get; private set; }
    public string? RefNo { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }

    private MemberAmountRightLog() { }

    public static MemberAmountRightLog Create(long rightId, long memberId, string operateType, decimal deltaAmount, decimal afterAmount, string? refNo, string operatorName, string? remark, DateTime utcNow) => new()
    {
        RightId = rightId,
        MemberId = memberId,
        OperateType = operateType.Trim().ToUpperInvariant(),
        DeltaAmount = PosMath.RoundHalfUp(deltaAmount),
        AfterAmount = PosMath.RoundHalfUp(afterAmount),
        RefNo = string.IsNullOrWhiteSpace(refNo) ? null : refNo.Trim(),
        OperatorName = operatorName ?? string.Empty,
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
        CreateTime = utcNow
    };
}

public sealed class MemberAmountPickup
{
    public const string StatusCompleted = "COMPLETED";
    public const string StatusRefunded = "REFUNDED";

    public long Id { get; private set; }
    public string PickupNo { get; private set; } = string.Empty;
    public long RightId { get; private set; }
    public long MemberId { get; private set; }
    public long GoodsId { get; private set; }
    public string GoodsName { get; private set; } = string.Empty;
    public string GoodsBarcode { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal GoodsAmount { get; private set; }
    public decimal DeductedRightAmount { get; private set; }
    public decimal MakeupPayAmount { get; private set; }
    public string? MakeupPayMethod { get; private set; }
    public string? PaymentsJson { get; private set; }
    public string Status { get; private set; } = StatusCompleted;
    public string OperatorName { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberAmountPickup() { }

    public static MemberAmountPickup Create(
        string pickupNo,
        long rightId,
        long memberId,
        long goodsId,
        string goodsName,
        string goodsBarcode,
        decimal quantity,
        decimal goodsAmount,
        decimal deductedRightAmount,
        decimal makeupPayAmount,
        string? makeupPayMethod,
        string operatorName,
        string? remark,
        DateTime utcNow,
        string? paymentsJson = null) => new()
    {
        PickupNo = pickupNo.Trim(),
        RightId = rightId,
        MemberId = memberId,
        GoodsId = goodsId,
        GoodsName = goodsName.Trim(),
        GoodsBarcode = goodsBarcode.Trim(),
        Quantity = PosMath.RoundHalfUp(quantity, PosMath.QuantityScale),
        GoodsAmount = PosMath.RoundHalfUp(goodsAmount),
        DeductedRightAmount = PosMath.RoundHalfUp(deductedRightAmount),
        MakeupPayAmount = PosMath.RoundHalfUp(makeupPayAmount),
        MakeupPayMethod = string.IsNullOrWhiteSpace(makeupPayMethod) ? null : makeupPayMethod.Trim().ToUpperInvariant(),
        PaymentsJson = string.IsNullOrWhiteSpace(paymentsJson) ? null : paymentsJson.Trim(),
        Status = StatusCompleted,
        OperatorName = operatorName ?? string.Empty,
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
        CreateTime = utcNow,
        UpdateTime = utcNow
    };

    /// <summary>AMOUNT 提货仅支持整单退回；重复退回抛 RefundRepeat (POS_REFUND_REPEAT)。</summary>
    public void MarkFullRefunded(string? reason, DateTime utcNow)
    {
        if (Status == StatusRefunded)
        {
            throw new BusinessException(BizErrorCode.RefundRepeat, "该金额权益提货单已全额退回，禁止重复退回。");
        }

        Status = StatusRefunded;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            Remark = string.IsNullOrWhiteSpace(Remark) ? $"[退回] {reason.Trim()}" : $"{Remark} | [退回] {reason.Trim()}";
        }
        UpdateTime = utcNow;
    }
}

public sealed class MemberTargetProgressLog
{
    public const string ActionSaleContribution = "SALE_CONTRIBUTION";
    public const string ActionRefundReviewRequired = "REFUND_REVIEW_REQUIRED";
    public const string ActionManualAdjust = "MANUAL_ADJUST";
    public const string ActionSupplement = "SUPPLEMENT";
    public const string ActionWaiver = "WAIVER";
    public const string ActionCreate = "CREATE";
    public const string ActionCancel = "CANCEL";

    public long Id { get; private set; }
    public long PlanId { get; private set; }
    public long MemberId { get; private set; }
    public string Action { get; private set; } = ActionSaleContribution;
    public decimal DeltaAmount { get; private set; }
    public decimal AfterAmount { get; private set; }
    public string? RefOrderNo { get; private set; }
    public string? RequestNo { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }

    private MemberTargetProgressLog() { }

    public static MemberTargetProgressLog Create(
        long planId,
        long memberId,
        decimal deltaAmount,
        decimal afterAmount,
        string? refOrderNo,
        string operatorName,
        string? remark,
        DateTime utcNow,
        string action = ActionSaleContribution,
        string? requestNo = null) => new()
    {
        PlanId = planId,
        MemberId = memberId,
        Action = string.IsNullOrWhiteSpace(action) ? ActionSaleContribution : action.Trim().ToUpperInvariant(),
        DeltaAmount = PosMath.RoundHalfUp(deltaAmount),
        AfterAmount = PosMath.RoundHalfUp(afterAmount),
        RefOrderNo = string.IsNullOrWhiteSpace(refOrderNo) ? null : refOrderNo.Trim(),
        RequestNo = string.IsNullOrWhiteSpace(requestNo) ? null : requestNo.Trim(),
        OperatorName = operatorName ?? string.Empty,
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
        CreateTime = utcNow
    };
}
