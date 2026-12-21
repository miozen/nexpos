using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Domain.Pos;

/// <summary>订单支付明细（对应旧版 oms_order_pay，支持动态组合支付）。</summary>
public sealed class SalesOrderPay
{
    public long Id { get; private set; }
    public string OrderNo { get; private set; } = string.Empty;
    public string PayMethodName { get; private set; } = string.Empty;
    public string? PayTag { get; private set; }
    public string PayMethodCode { get; private set; } = string.Empty;
    public decimal OriginalAmount { get; private set; }
    /// <summary>净入账（D-01 修复：现金行扣除找零后）。</summary>
    public decimal NetAmount { get; private set; }
    /// <summary>找零分配（D-01 修复：仅现金行 > 0，不再恒为 0）。</summary>
    public decimal ChangeAllocated { get; private set; }
    public decimal PayAmount { get; private set; }
    public DateTime CreateTime { get; private set; }

    private SalesOrderPay() { }

    public static SalesOrderPay Create(
        string orderNo, string payMethodCode, string payMethodName, string? payTag,
        decimal originalAmount, decimal netAmount, decimal changeAllocated, DateTime utcNow) => new()
    {
        OrderNo = orderNo,
        PayMethodCode = payMethodCode,
        PayMethodName = payMethodName,
        PayTag = payTag,
        OriginalAmount = PosMath.RoundHalfUp(originalAmount),
        NetAmount = PosMath.RoundHalfUp(netAmount),
        ChangeAllocated = PosMath.RoundHalfUp(changeAllocated),
        PayAmount = PosMath.RoundHalfUp(originalAmount),
        CreateTime = utcNow
    };

    public static SalesOrderPay Restore(
        long id, string orderNo, string payMethodCode, string payMethodName, string? payTag,
        decimal originalAmount, decimal netAmount, decimal changeAllocated, DateTime createTime)
    {
        var pay = Create(orderNo, payMethodCode, payMethodName, payTag, originalAmount, netAmount, changeAllocated, createTime);
        pay.Id = id;
        return pay;
    }
}

/// <summary>订单操作日志（对应旧版 oms_order_log，description 存 JSON）。</summary>
public sealed class OrderLog
{
    public long Id { get; private set; }
    public long OrderId { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public string? CreateBy { get; private set; }
    public DateTime CreateTime { get; private set; }

    private OrderLog() { }

    public static OrderLog Create(long orderId, string description, string? createBy, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "订单日志描述不能为空且不得超过 2000 个字符。");
        }

        return new OrderLog
        {
            OrderId = orderId,
            Description = description,
            CreateBy = createBy,
            CreateTime = utcNow
        };
    }
}

/// <summary>退款防重放幂等（对应旧版 oms_refund_idempotent，单店去租户）。</summary>
public sealed class RefundIdempotent
{
    public string ReqId { get; private set; } = string.Empty;
    public string BizType { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }

    private RefundIdempotent() { }

    public static RefundIdempotent Create(string reqId, string bizType, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(reqId) || reqId.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "退款请求号不能为空且不得超过 64 个字符。");
        }

        if (string.IsNullOrWhiteSpace(bizType) || bizType.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "退款业务类型不能为空。");
        }

        return new RefundIdempotent
        {
            ReqId = reqId.Trim(),
            BizType = bizType.Trim().ToUpperInvariant(),
            CreateTime = utcNow
        };
    }

    public const string BizFullRefund = "FULL_REFUND";
    public const string BizPartialRefund = "PARTIAL_REFUND";
}

/// <summary>
/// 交易业务单据日序列（对应旧版 trade_business_document_sequence，单店去租户）。
/// 单号 = 前缀 + yyyyMMddHHmmss + %04d 日序号（1-9999）。
/// </summary>
public sealed class DocumentSequence
{
    public long Id { get; private set; }
    public string DocumentPrefix { get; private set; } = string.Empty;
    /// <summary>业务日期 yyyyMMdd。</summary>
    public string BusinessDate { get; private set; } = string.Empty;
    public int SequenceValue { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private DocumentSequence() { }

    public static DocumentSequence Create(string prefix, string businessDate, int sequence, DateTime utcNow) => new()
    {
        DocumentPrefix = prefix,
        BusinessDate = businessDate,
        SequenceValue = sequence,
        CreateTime = utcNow,
        UpdateTime = utcNow
    };

    public static string ComposeOrderNo(string prefix, DateTime localNow, int sequence)
    {
        if (sequence < 1 || sequence > 9999)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "单据日序号超出 1-9999 范围。");
        }

        return $"{prefix}{localNow:yyyyMMddHHmmss}{sequence:0000}";
    }
}
