namespace NexPOS.Domain.Members;

/// <summary>
/// P2.4 为完整复刻删除守卫、导入发券、合并与订单依赖创建的最小兼容实体。
/// 这些实体只承载历史数据映射与只读/存在性查询，不代表 P4 充值/权益业务或 P3 收银交易已经实现。
/// </summary>

public sealed class MemberCoupon
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public long RuleId { get; private set; }
    public string Status { get; private set; } = string.Empty;
    public DateTime GetTime { get; private set; }
    public string? OrderNo { get; private set; }
    public DateTime? UseTime { get; private set; }
    /// <summary>D-05 精准红冲：记录发券来源充值单号，红冲时仅作废本单发放的未用券。</summary>
    public string? SourceOrderNo { get; private set; }

    private MemberCoupon() { }

    public static MemberCoupon Create(long memberId, long ruleId, DateTime getTime, string? sourceOrderNo = null) => new()
    {
        MemberId = memberId,
        RuleId = ruleId,
        Status = "UNUSED",
        GetTime = getTime,
        SourceOrderNo = string.IsNullOrWhiteSpace(sourceOrderNo) ? null : sourceOrderNo.Trim()
    };

    public static MemberCoupon Restore(long id, long memberId, long ruleId, string status, DateTime getTime,
        string? orderNo = null, DateTime? useTime = null, string? sourceOrderNo = null)
    {
        var coupon = Create(memberId, ruleId, getTime, sourceOrderNo);
        coupon.Id = id;
        coupon.Status = status;
        coupon.OrderNo = orderNo;
        coupon.UseTime = useTime;
        return coupon;
    }

    public void TransferTo(long memberId) => MemberId = memberId;

    public void MarkVoided() => Status = "VOID";
}

public sealed class RechargeOrder
{
    public const string StatusPaid = "PAID";
    public const string StatusVoid = "VOID";

    public const string TypeBalance = "BALANCE";
    public const string TypeCoupon = "COUPON";
    public const string TypeVoucher = "VOUCHER";

    public long Id { get; private set; }
    public string OrderNo { get; private set; } = string.Empty;
    public long MemberId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public decimal GiftCoupon { get; private set; }
    public decimal RealAmount { get; private set; }
    public string Status { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }

    private RechargeOrder() { }

    public static RechargeOrder Create(
        string orderNo,
        long memberId,
        string type,
        decimal amount,
        decimal giftCoupon,
        decimal realAmount,
        string? remark,
        DateTime createTime)
    {
        if (string.IsNullOrWhiteSpace(orderNo) || orderNo.Trim().Length > 64)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "充值单号无效。");
        }

        return new RechargeOrder
        {
            OrderNo = orderNo.Trim(),
            MemberId = memberId,
            Type = type.Trim().ToUpperInvariant(),
            Amount = Shared.PosMath.RoundHalfUp(amount, Shared.PosMath.MoneyScale),
            GiftCoupon = Shared.PosMath.RoundHalfUp(giftCoupon, Shared.PosMath.MoneyScale),
            RealAmount = Shared.PosMath.RoundHalfUp(realAmount, Shared.PosMath.MoneyScale),
            Status = StatusPaid,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim()[..Math.Min(remark.Trim().Length, 255)],
            CreateTime = createTime
        };
    }

    public static RechargeOrder Restore(long id, string orderNo, long memberId, string type, decimal amount,
        decimal giftCoupon, decimal realAmount, string status, string? remark, DateTime createTime) => new()
    {
        Id = id,
        OrderNo = orderNo,
        MemberId = memberId,
        Type = type,
        Amount = amount,
        GiftCoupon = giftCoupon,
        RealAmount = realAmount,
        Status = status,
        Remark = remark,
        CreateTime = createTime
    };

    public void MarkVoid(string? reason)
    {
        if (Status == StatusVoid)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "该充值单已红冲，请勿重复操作。");
        }

        Status = StatusVoid;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var note = string.IsNullOrWhiteSpace(Remark) ? $"[红冲] {reason.Trim()}" : $"{Remark} | [红冲] {reason.Trim()}";
            Remark = note.Length <= 255 ? note : note[..255];
        }
    }
}

public sealed class MemberQuantityRight
{
    public const string StatusActive = "ACTIVE";
    public const string StatusExhausted = "EXHAUSTED";
    public const string StatusCancelled = "CANCELLED";

    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = StatusActive;
    public long BrandId { get; private set; }
    public long? TierId { get; private set; }
    public string TierName { get; private set; } = string.Empty;
    public long? GoodsId { get; private set; }
    public string GoodsName { get; private set; } = string.Empty;
    public decimal TotalQty { get; private set; }
    public decimal RemainingQty { get; private set; }
    public decimal SalePrice { get; private set; }
    public decimal PayAmount { get; private set; }
    public string? RequestNo { get; private set; }
    public string? Remark { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberQuantityRight() { }

    public static MemberQuantityRight Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status,
        CreateTime = DateTime.UtcNow,
        UpdateTime = DateTime.UtcNow
    };

    public static MemberQuantityRight Create(
        long memberId,
        long brandId,
        long? tierId,
        string tierName,
        long? goodsId,
        string? goodsName,
        decimal totalQty,
        decimal salePrice,
        decimal payAmount,
        string? requestNo,
        string? remark,
        string operatorName,
        DateTime utcNow)
    {
        if (totalQty <= 0m)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "购买数量权益必须大于 0。");
        }

        var qty = Shared.PosMath.RoundHalfUp(totalQty, Shared.PosMath.QuantityScale);
        return new MemberQuantityRight
        {
            MemberId = memberId,
            BrandId = brandId,
            TierId = tierId,
            TierName = string.IsNullOrWhiteSpace(tierName) ? "数量权益" : tierName.Trim(),
            GoodsId = goodsId,
            GoodsName = goodsName?.Trim() ?? string.Empty,
            TotalQty = qty,
            RemainingQty = qty,
            SalePrice = Shared.PosMath.RoundHalfUp(salePrice),
            PayAmount = Shared.PosMath.RoundHalfUp(payAmount),
            RequestNo = string.IsNullOrWhiteSpace(requestNo) ? null : requestNo.Trim(),
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            OperatorName = operatorName ?? string.Empty,
            Status = StatusActive,
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    public void Pickup(decimal qty, DateTime utcNow)
    {
        if (Status != StatusActive)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "当前数量权益状态不可提货。");
        }

        var rounded = Shared.PosMath.RoundHalfUp(qty, Shared.PosMath.QuantityScale);
        if (rounded <= 0m || rounded > RemainingQty)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, $"提货数量超出可用余额（当前剩余 {RemainingQty:0.##}）。");
        }

        RemainingQty = Shared.PosMath.RoundHalfUp(RemainingQty - rounded, Shared.PosMath.QuantityScale);
        if (RemainingQty == 0m)
        {
            Status = StatusExhausted;
        }
        UpdateTime = utcNow;
    }

    public void ReturnQty(decimal qty, DateTime utcNow)
    {
        if (Status == StatusCancelled)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "已作废的数量权益不可退回。");
        }

        var rounded = Shared.PosMath.RoundHalfUp(qty, Shared.PosMath.QuantityScale);
        if (rounded <= 0m || RemainingQty + rounded > TotalQty)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "退回数量超过已提货数量。");
        }

        RemainingQty = Shared.PosMath.RoundHalfUp(RemainingQty + rounded, Shared.PosMath.QuantityScale);
        if (RemainingQty > 0m)
        {
            Status = StatusActive;
        }
        UpdateTime = utcNow;
    }

    public void Cancel(string? reason, DateTime utcNow)
    {
        if (Status == StatusCancelled)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "该数量权益已作废。");
        }

        Status = StatusCancelled;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            Remark = string.IsNullOrWhiteSpace(Remark) ? $"[作废] {reason.Trim()}" : $"{Remark} | [作废] {reason.Trim()}";
        }
        UpdateTime = utcNow;
    }
}

public sealed class MemberAmountRight
{
    public const string StatusActive = "ACTIVE";
    public const string StatusExhausted = "EXHAUSTED";
    public const string StatusCancelled = "CANCELLED";

    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = StatusActive;
    public long BrandId { get; private set; }
    public long? PackageId { get; private set; }
    public string PackageName { get; private set; } = string.Empty;
    public decimal TotalAmount { get; private set; }
    public decimal RemainingAmount { get; private set; }
    public decimal SalePrice { get; private set; }
    public decimal PayAmount { get; private set; }
    public string? RequestNo { get; private set; }
    public string? PaymentsJson { get; private set; }
    public string? Remark { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberAmountRight() { }

    public static MemberAmountRight Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status,
        CreateTime = DateTime.UtcNow,
        UpdateTime = DateTime.UtcNow
    };

    public static MemberAmountRight Create(
        long memberId,
        long brandId,
        long? packageId,
        string packageName,
        decimal totalAmount,
        decimal salePrice,
        decimal payAmount,
        string? requestNo,
        string? remark,
        string operatorName,
        DateTime utcNow,
        string? paymentsJson = null)
    {
        if (totalAmount <= 0m)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "金额权益包面额必须大于 0。");
        }

        var amt = Shared.PosMath.RoundHalfUp(totalAmount);
        return new MemberAmountRight
        {
            MemberId = memberId,
            BrandId = brandId,
            PackageId = packageId,
            PackageName = string.IsNullOrWhiteSpace(packageName) ? "金额权益包" : packageName.Trim(),
            TotalAmount = amt,
            RemainingAmount = amt,
            SalePrice = Shared.PosMath.RoundHalfUp(salePrice),
            PayAmount = Shared.PosMath.RoundHalfUp(payAmount),
            RequestNo = string.IsNullOrWhiteSpace(requestNo) ? null : requestNo.Trim(),
            PaymentsJson = string.IsNullOrWhiteSpace(paymentsJson) ? null : paymentsJson.Trim(),
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            OperatorName = operatorName ?? string.Empty,
            Status = StatusActive,
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    public void Consume(decimal deductAmount, DateTime utcNow)
    {
        if (Status != StatusActive)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "当前金额权益包状态不可提货核销。");
        }

        var rounded = Shared.PosMath.RoundHalfUp(deductAmount);
        if (rounded <= 0m || rounded > RemainingAmount)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.InsufficientBalance, $"金额权益余额不足（当前剩余 ¥{RemainingAmount:0.00}）。");
        }

        RemainingAmount = Shared.PosMath.RoundHalfUp(RemainingAmount - rounded);
        if (RemainingAmount == 0m)
        {
            Status = StatusExhausted;
        }
        UpdateTime = utcNow;
    }

    public void RestoreAmount(decimal amount, DateTime utcNow)
    {
        if (Status == StatusCancelled)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "已作废的金额权益包不可退回。");
        }

        var rounded = Shared.PosMath.RoundHalfUp(amount);
        if (rounded <= 0m || RemainingAmount + rounded > TotalAmount)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "退回金额超过已核销额度。");
        }

        RemainingAmount = Shared.PosMath.RoundHalfUp(RemainingAmount + rounded);
        if (RemainingAmount > 0m)
        {
            Status = StatusActive;
        }
        UpdateTime = utcNow;
    }

    public void Cancel(string? reason, DateTime utcNow)
    {
        if (Status == StatusCancelled)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "该金额权益包已作废。");
        }

        Status = StatusCancelled;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            Remark = string.IsNullOrWhiteSpace(Remark) ? $"[作废] {reason.Trim()}" : $"{Remark} | [作废] {reason.Trim()}";
        }
        UpdateTime = utcNow;
    }
}

public sealed class MemberTargetPlan
{
    public const string StatusActive = "ACTIVE";
    public const string StatusAchieved = "ACHIEVED";
    public const string StatusCancelled = "CANCELLED";

    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = StatusActive;
    public long BrandId { get; private set; }
    public long? TierId { get; private set; }
    public string PlanName { get; private set; } = string.Empty;
    public decimal TargetAmount { get; private set; }
    public decimal CurrentAmount { get; private set; }
    public string UpgradeLevelCode { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public DateTime? AchievedTime { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberTargetPlan() { }

    public static MemberTargetPlan Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status,
        CreateTime = DateTime.UtcNow,
        UpdateTime = DateTime.UtcNow
    };

    public static MemberTargetPlan Create(
        long memberId,
        long brandId,
        long? tierId,
        string planName,
        decimal targetAmount,
        string upgradeLevelCode,
        string? remark,
        string operatorName,
        DateTime utcNow,
        decimal initialProgress = 0m)
    {
        if (targetAmount <= 0m)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "升级目标金额必须大于 0。");
        }

        if (string.IsNullOrWhiteSpace(upgradeLevelCode))
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "目标升级等级不能为空。");
        }

        var roundedTarget = Shared.PosMath.RoundHalfUp(targetAmount);
        var roundedInitial = Shared.PosMath.RoundHalfUp(initialProgress);
        if (roundedInitial < 0m || roundedInitial > roundedTarget)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, $"初始进度必须在 0 到目标金额（¥{roundedTarget:0.00}）之间。");
        }

        var achieved = roundedInitial >= roundedTarget;
        return new MemberTargetPlan
        {
            MemberId = memberId,
            BrandId = brandId,
            TierId = tierId,
            PlanName = string.IsNullOrWhiteSpace(planName) ? "累计消费升级计划" : planName.Trim(),
            TargetAmount = roundedTarget,
            CurrentAmount = roundedInitial,
            UpgradeLevelCode = upgradeLevelCode.Trim(),
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            OperatorName = operatorName ?? string.Empty,
            Status = achieved ? StatusAchieved : StatusActive,
            AchievedTime = achieved ? utcNow : null,
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    /// <summary>记录累计消费进度；若本笔触发达标，返回 true 供应用层自动晋升会员品牌等级。</summary>
    public bool AddContribution(decimal delta, DateTime utcNow)
    {
        if (Status != StatusActive)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "当前升级计划已结束或已作废，无法继续累计。");
        }

        var rounded = Shared.PosMath.RoundHalfUp(delta);
        if (rounded <= 0m)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "累计进度金额必须大于 0。");
        }

        CurrentAmount = Shared.PosMath.RoundHalfUp(CurrentAmount + rounded);
        UpdateTime = utcNow;
        if (CurrentAmount >= TargetAmount)
        {
            Status = StatusAchieved;
            AchievedTime = utcNow;
            return true;
        }

        return false;
    }

    public void Cancel(string? reason, DateTime utcNow)
    {
        if (Status != StatusActive)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.StateConflict, "仅进行中的升级计划可以取消。");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "请填写取消原因。");
        }

        Status = StatusCancelled;
        var trimmed = reason.Trim();
        Remark = string.IsNullOrWhiteSpace(Remark) ? $"[取消] {trimmed}" : $"{Remark} | [取消] {trimmed}";
        UpdateTime = utcNow;
    }
}

/// <summary>
/// 旧版 oms_order 映射，P2.4 最小投影在 P3 扩展为完整交易字段（D-026 第 3 条：不另起第二套订单口径）。
/// 金额按 scale=2 定点语义，状态/枚举见 Domain.Pos.OrderStatus。
/// </summary>
public sealed class SalesOrder
{
    public const string StatusUnpaid = "UNPAID";
    public const string StatusPaid = "PAID";
    public const string StatusPartialRefunded = "PARTIAL_REFUNDED";
    public const string StatusRefunded = "REFUNDED";
    public const string StatusClosed = "CLOSED";
    public const string StatusReturn = "RETURN"; // 历史码

    public long Id { get; private set; }
    public string OrderNo { get; private set; } = string.Empty;
    /// <summary>客户端幂等请求号（uk_order_request_no）。</summary>
    public string? RequestNo { get; private set; }
    public string MemberName { get; private set; } = "零售";
    public long MemberId { get; private set; }
    public bool Vip { get; private set; }
    public string Status { get; private set; } = StatusPaid;
    public string? Contact { get; private set; }
    public string? Province { get; private set; }
    public string? City { get; private set; }
    public string? District { get; private set; }
    public string? Address { get; private set; }
    public decimal CostAmount { get; private set; }
    public decimal TotalAmount { get; private set; }
    public decimal PayAmount { get; private set; }
    public decimal CouponAmount { get; private set; }
    public decimal FinalSalesAmount { get; private set; }
    public decimal UseVoucherAmount { get; private set; }
    public decimal ManualDiscountAmount { get; private set; }
    public decimal RetailAmount { get; private set; }
    public decimal MemberAmount { get; private set; }
    public decimal PrivilegeAmount { get; private set; }
    public decimal ActualCouponDeduct { get; private set; }
    public decimal WaivedCouponAmount { get; private set; }
    public string? Remark { get; private set; }
    /// <summary>D-027 #5：新版新增退款原因字段（旧版无，获许可的产品变更）。</summary>
    public string? RefundReason { get; private set; }
    public DateTime PaymentTime { get; private set; }
    public DateTime? CompletionTime { get; private set; }
    public string? CreateBy { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime? UpdateTime { get; private set; }

    private SalesOrder() { }

    /// <summary>P2.4 兼容工厂：保留原始 5 参数签名，供删除守卫/Top20 只读查询使用。</summary>
    public static SalesOrder Restore(long id, string orderNo, long memberId, string status, DateTime createTime) => new()
    {
        Id = id,
        OrderNo = orderNo,
        MemberId = memberId,
        Status = status,
        CreateTime = createTime
    };

    /// <summary>P3 完整工厂：正式结算建单。金额均为 scale=2。</summary>
    public static SalesOrder Create(
        string orderNo,
        string? requestNo,
        string memberName,
        long memberId,
        bool vip,
        string status,
        decimal costAmount,
        decimal totalAmount,
        decimal payAmount,
        decimal couponAmount,
        decimal finalSalesAmount,
        decimal useVoucherAmount,
        decimal manualDiscountAmount,
        decimal retailAmount,
        decimal memberAmount,
        decimal privilegeAmount,
        decimal actualCouponDeduct,
        decimal waivedCouponAmount,
        string? remark,
        DateTime paymentTime,
        string? createBy,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(orderNo) || orderNo.Trim().Length > 64)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "订单号不能为空且不得超过 64 个字符。");
        }

        return new SalesOrder
        {
            OrderNo = orderNo.Trim(),
            RequestNo = string.IsNullOrWhiteSpace(requestNo) ? null : requestNo.Trim(),
            MemberName = string.IsNullOrWhiteSpace(memberName) ? "零售" : memberName.Trim(),
            MemberId = memberId,
            Vip = vip,
            Status = string.IsNullOrWhiteSpace(status) ? StatusPaid : status.Trim().ToUpperInvariant(),
            CostAmount = Shared.PosMath.RoundHalfUp(costAmount),
            TotalAmount = Shared.PosMath.RoundHalfUp(totalAmount),
            PayAmount = Shared.PosMath.RoundHalfUp(payAmount),
            CouponAmount = Shared.PosMath.RoundHalfUp(couponAmount),
            FinalSalesAmount = Shared.PosMath.RoundHalfUp(finalSalesAmount),
            UseVoucherAmount = Shared.PosMath.RoundHalfUp(useVoucherAmount),
            ManualDiscountAmount = Shared.PosMath.RoundHalfUp(manualDiscountAmount),
            RetailAmount = Shared.PosMath.RoundHalfUp(retailAmount),
            MemberAmount = Shared.PosMath.RoundHalfUp(memberAmount),
            PrivilegeAmount = Shared.PosMath.RoundHalfUp(privilegeAmount),
            ActualCouponDeduct = Shared.PosMath.RoundHalfUp(actualCouponDeduct),
            WaivedCouponAmount = Shared.PosMath.RoundHalfUp(waivedCouponAmount),
            Remark = remark,
            PaymentTime = paymentTime,
            CreateBy = createBy,
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    /// <summary>退款：按旧版部分退/整单退规则更新状态与金额（D-03 保留不清零优惠字段）。</summary>
    public void ApplyPartialRefund(decimal salesAmountDelta, decimal costAmountDelta, decimal couponAmountDelta, decimal couponDeductDelta, DateTime utcNow)
    {
        FinalSalesAmount = Math.Max(0m, FinalSalesAmount - Shared.PosMath.RoundHalfUp(salesAmountDelta));
        CostAmount = Math.Max(0m, CostAmount - Shared.PosMath.RoundHalfUp(costAmountDelta));
        CouponAmount = Math.Max(0m, CouponAmount - Shared.PosMath.RoundHalfUp(couponAmountDelta));
        ActualCouponDeduct = Math.Max(0m, ActualCouponDeduct - Shared.PosMath.RoundHalfUp(couponDeductDelta));
        Status = StatusPartialRefunded;
        UpdateTime = utcNow;
    }

    /// <summary>整单退（updateRefundStatusToFull）：清零 7 个金额字段。</summary>
    public void ApplyFullRefund(DateTime utcNow)
    {
        Status = StatusRefunded;
        FinalSalesAmount = 0m;
        CostAmount = 0m;
        CouponAmount = 0m;
        ActualCouponDeduct = 0m;
        UseVoucherAmount = 0m;
        ManualDiscountAmount = 0m;
        WaivedCouponAmount = 0m;
        CompletionTime = utcNow;
        UpdateTime = utcNow;
    }

    /// <summary>部分退升级整单退（checkAndUpgradeToFullRefund）：仅改状态不清零金额（D-03 保留）。</summary>
    public void UpgradeToFullRefundKeepAmount(DateTime utcNow)
    {
        Status = StatusRefunded;
        UpdateTime = utcNow;
    }

    public void SetRefundReason(string? reason)
    {
        RefundReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }

    public bool CanRefund() => Status == StatusPaid || Status == StatusPartialRefunded;
}

/// <summary>旧版 oms_order_detail 映射，P3 扩展为完整明细字段。</summary>
public sealed class SalesOrderItem
{
    public long Id { get; private set; }
    public string OrderNo { get; private set; } = string.Empty;
    public string? Status { get; private set; }
    public long GoodsId { get; private set; }
    public long? BrandId { get; private set; }
    public string GoodsBarcode { get; private set; } = string.Empty;
    public string GoodsName { get; private set; } = string.Empty;
    public decimal GoodsPrice { get; private set; }
    public decimal SalePrice { get; private set; }
    public decimal PurchasePrice { get; private set; }
    public decimal VipPrice { get; private set; }
    public decimal Coupon { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal ReturnQuantity { get; private set; }
    public long? CategoryId { get; private set; }
    public string? CategoryName { get; private set; }

    private SalesOrderItem() { }

    public static SalesOrderItem Restore(long id, string orderNo, long goodsId, string goodsName, decimal quantity, decimal returnQuantity) => new()
    {
        Id = id,
        OrderNo = orderNo,
        GoodsId = goodsId,
        GoodsName = goodsName,
        Quantity = quantity,
        ReturnQuantity = returnQuantity
    };

    /// <summary>P3 完整工厂。价格快照均为 scale=2。</summary>
    public static SalesOrderItem Create(
        string orderNo,
        long goodsId,
        long? brandId,
        string barcode,
        string goodsName,
        decimal goodsPrice,
        decimal salePrice,
        decimal purchasePrice,
        decimal vipPrice,
        decimal coupon,
        decimal quantity,
        long? categoryId,
        string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(orderNo) || orderNo.Trim().Length > 64)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "订单号不能为空且不得超过 64 个字符。");
        }

        if (quantity <= 0m)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.ValidationFailed, "订单明细数量必须大于 0。");
        }

        return new SalesOrderItem
        {
            OrderNo = orderNo.Trim(),
            GoodsId = goodsId,
            BrandId = brandId,
            GoodsBarcode = barcode,
            GoodsName = goodsName,
            GoodsPrice = Shared.PosMath.RoundHalfUp(goodsPrice),
            SalePrice = Shared.PosMath.RoundHalfUp(salePrice),
            PurchasePrice = Shared.PosMath.RoundHalfUp(purchasePrice),
            VipPrice = Shared.PosMath.RoundHalfUp(vipPrice),
            Coupon = Shared.PosMath.RoundHalfUp(coupon),
            Quantity = quantity,
            ReturnQuantity = 0m,
            CategoryId = categoryId,
            CategoryName = categoryName
        };
    }

    /// <summary>退货：累加退货数量。</summary>
    public void AddReturn(decimal qty)
    {
        if (qty <= 0m || ReturnQuantity + qty > Quantity)
        {
            throw new Shared.BusinessException(Shared.BizErrorCode.RefundQtyInvalid, "退货数量无效。");
        }

        ReturnQuantity += qty;
    }

    public decimal RemainingReturnable => Quantity - ReturnQuantity;
}
