namespace WanxiangPOS.Domain.Members;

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

    private MemberCoupon() { }

    public static MemberCoupon Create(long memberId, long ruleId, DateTime getTime) => new()
    {
        MemberId = memberId,
        RuleId = ruleId,
        Status = "UNUSED",
        GetTime = getTime
    };

    public static MemberCoupon Restore(long id, long memberId, long ruleId, string status, DateTime getTime,
        string? orderNo = null, DateTime? useTime = null)
    {
        var coupon = Create(memberId, ruleId, getTime);
        coupon.Id = id;
        coupon.Status = status;
        coupon.OrderNo = orderNo;
        coupon.UseTime = useTime;
        return coupon;
    }

    public void TransferTo(long memberId) => MemberId = memberId;
}

public sealed class RechargeOrder
{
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
}

public sealed class MemberQuantityRight
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = string.Empty;

    private MemberQuantityRight() { }

    public static MemberQuantityRight Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status
    };
}

public sealed class MemberAmountRight
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = string.Empty;

    private MemberAmountRight() { }

    public static MemberAmountRight Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status
    };
}

public sealed class MemberTargetPlan
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Status { get; private set; } = string.Empty;

    private MemberTargetPlan() { }

    public static MemberTargetPlan Restore(long id, long memberId, string status) => new()
    {
        Id = id,
        MemberId = memberId,
        Status = status
    };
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
