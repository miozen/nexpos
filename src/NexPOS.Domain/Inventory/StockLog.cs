using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Inventory;

/// <summary>
/// 库存流水（对应旧版 gms_stock_log，单店去租户）。
/// 1:1 复刻：type 取值、有符号 quantity、after_quantity 的 int 截断、成本快照与资产影响。
/// 例外（D-024）：手工改库存写 MANUAL 流水。
/// </summary>
public sealed class StockLog
{
    public long Id { get; private set; }
    public long GoodsId { get; private set; }
    public string GoodsName { get; private set; } = string.Empty;
    public string? GoodsBarcode { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal AfterQuantity { get; private set; }
    public string? OrderNo { get; private set; }
    public string? Remark { get; private set; }
    public string? Creator { get; private set; }
    public decimal CostPriceSnapshot { get; private set; }
    public decimal ImpactAmount { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private StockLog()
    {
    }

    public static StockLog Create(
        long goodsId, string goodsName, string? barcode, string type,
        decimal quantity, decimal afterQuantity, string? orderNo, string? remark,
        string? creator, decimal costPriceSnapshot, decimal impactAmount, DateTime utcNow)
    {
        if (goodsId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品 ID 必须为正数。");
        }

        if (string.IsNullOrWhiteSpace(goodsName) || goodsName.Trim().Length > 255)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "流水商品名称不能为空且不得超过 255 个字符。");
        }

        if (string.IsNullOrWhiteSpace(type) || type.Trim().Length > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "流水类型不能为空且不得超过 50 个字符。");
        }

        var log = new StockLog
        {
            GoodsId = goodsId,
            GoodsName = goodsName.Trim(),
            GoodsBarcode = Cut(barcode, 100),
            Type = type.Trim().ToUpperInvariant(),
            Quantity = PosMath.RoundHalfUp(quantity, PosMath.QuantityScale),
            AfterQuantity = PosMath.RoundHalfUp(afterQuantity, PosMath.QuantityScale),
            OrderNo = Cut(orderNo, 64),
            Remark = Cut(remark, 255),
            Creator = Cut(creator, 64),
            CostPriceSnapshot = PosMath.RoundHalfUp(costPriceSnapshot, PosMath.MoneyScale),
            ImpactAmount = PosMath.RoundHalfUp(impactAmount, PosMath.MoneyScale),
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
        return log;
    }

    /// <summary>为 P6 历史数据导入保留原始主键。</summary>
    public static StockLog Restore(
        long id, long goodsId, string goodsName, string? barcode, string type,
        decimal quantity, decimal afterQuantity, string? orderNo, string? remark,
        string? creator, decimal costPriceSnapshot, decimal impactAmount, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var log = Create(goodsId, goodsName, barcode, type, quantity, afterQuantity, orderNo, remark,
            creator, costPriceSnapshot, impactAmount, updatedAtUtc);
        log.Id = id;
        log.CreatedAtUtc = createdAtUtc;
        log.UpdatedAtUtc = updatedAtUtc;
        return log;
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
