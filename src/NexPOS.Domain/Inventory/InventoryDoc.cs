using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Inventory;

/// <summary>
/// 库存单据（对应旧版 gms_inventory_doc，单店去租户）。
/// 1:1 复刻旧版 doc_type / 单号前缀 / total_qty(int) / total_amount(decimal10,2) 语义。
/// </summary>
public sealed class InventoryDoc
{
    public const string TypeInbound = "INBOUND";
    public const string TypeCheck = "CHECK";
    public const string TypeOutbound = "OUTBOUND";
    public const string TypeSale = "SALE";
    public const string TypeReturn = "RETURN";
    public const string TypeMemberPickup = "MEMBER_PICKUP";
    public const string TypeMemberPickupReturn = "MEMBER_PICKUP_RETURN";
    public const string TypeManual = "MANUAL";

    public long Id { get; private set; }
    public string DocNo { get; private set; } = string.Empty;
    public string DocType { get; private set; } = string.Empty;
    public int TotalQty { get; private set; }
    public decimal TotalAmount { get; private set; }
    public string? Operator { get; private set; }
    public string? Remark { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private InventoryDoc()
    {
    }

    public static string PrefixFor(string docType) => docType switch
    {
        TypeInbound => "RK",
        TypeCheck => "PD",
        TypeOutbound => "BS",
        TypeSale => "XS-",
        TypeReturn => "TH",
        TypeMemberPickup => "MP-",
        TypeMemberPickupReturn => "MPR-",
        TypeManual => "SG",
        _ => "QT"
    };

    public static InventoryDoc Create(string docNo, string docType, string? operat, string? remark, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(docNo) || docNo.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "单据号不能为空且不得超过 32 个字符。");
        }

        var doc = new InventoryDoc
        {
            DocNo = docNo.Trim(),
            DocType = string.IsNullOrWhiteSpace(docType) ? TypeInbound : docType.Trim().ToUpperInvariant(),
            Operator = Normalize(operat, 64),
            Remark = Normalize(remark, 255),
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
        return doc;
    }

    /// <summary>为 P6 历史数据导入保留原始主键与统计值。</summary>
    public static InventoryDoc Restore(
        long id, string docNo, string docType, int totalQty, decimal totalAmount,
        string? operat, string? remark, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var doc = Create(docNo, docType, operat, remark, updatedAtUtc);
        doc.Id = id;
        doc.TotalQty = totalQty;
        doc.TotalAmount = PosMath.RoundHalfUp(totalAmount, PosMath.MoneyScale);
        doc.CreatedAtUtc = createdAtUtc;
        doc.UpdatedAtUtc = updatedAtUtc;
        return doc;
    }

    public void SetTotals(int totalQty, decimal totalAmount, DateTime utcNow)
    {
        TotalQty = totalQty;
        TotalAmount = PosMath.RoundHalfUp(totalAmount, PosMath.MoneyScale);
        UpdatedAtUtc = utcNow;
    }

    private static string? Normalize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new BusinessException(BizErrorCode.ValidationFailed, $"输入内容不得超过 {maxLength} 个字符。");
    }
}
