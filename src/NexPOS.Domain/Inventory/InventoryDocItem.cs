using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Inventory;

/// <summary>
/// 库存单据明细（对应旧版 gms_inventory_doc_item）。1:1 复刻 int 数量与前后库存快照字段。
/// </summary>
public sealed class InventoryDocItem
{
    public long Id { get; private set; }
    public string DocNo { get; private set; } = string.Empty;
    public long GoodsId { get; private set; }
    public string? GoodsName { get; private set; }
    public string? Barcode { get; private set; }
    public int ChangeQty { get; private set; }
    public decimal CostPrice { get; private set; }
    public long PreStock { get; private set; }
    public long AfterStock { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private InventoryDocItem()
    {
    }

    public static InventoryDocItem Create(
        string docNo, long goodsId, string? goodsName, string? barcode,
        int changeQty, decimal costPrice, long preStock, long afterStock, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(docNo) || docNo.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "单据号不能为空且不得超过 32 个字符。");
        }

        if (goodsId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品 ID 必须为正数。");
        }

        var item = new InventoryDocItem { CreatedAtUtc = utcNow, UpdatedAtUtc = utcNow };
        item.Update(goodsName, barcode, changeQty, costPrice, preStock, afterStock, utcNow);
        item.DocNo = docNo.Trim();
        item.GoodsId = goodsId;
        return item;
    }

    /// <summary>为 P6 历史数据导入保留原始主键。</summary>
    public static InventoryDocItem Restore(
        long id, string docNo, long goodsId, string? goodsName, string? barcode,
        int changeQty, decimal costPrice, long preStock, long afterStock, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var item = Create(docNo, goodsId, goodsName, barcode, changeQty, costPrice, preStock, afterStock, updatedAtUtc);
        item.Id = id;
        item.CreatedAtUtc = createdAtUtc;
        item.UpdatedAtUtc = updatedAtUtc;
        return item;
    }

    public void Update(string? goodsName, string? barcode, int changeQty, decimal costPrice, long preStock, long afterStock, DateTime utcNow)
    {
        GoodsName = Cut(goodsName, 128);
        Barcode = Cut(barcode, 64);
        ChangeQty = changeQty;
        CostPrice = PosMath.RoundHalfUp(costPrice, PosMath.MoneyScale);
        PreStock = preStock;
        AfterStock = afterStock;
        UpdatedAtUtc = utcNow;
    }

    private static string? Cut(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}
