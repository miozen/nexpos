using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 组合套餐明细（对应旧版 gms_goods_combo）：一个套餐商品包含若干子单品及数量。
/// </summary>
public sealed class ProductCombo
{
    public long Id { get; private set; }
    public long ComboGoodsId { get; private set; }
    public long SubGoodsId { get; private set; }
    public int SubGoodsQty { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private ProductCombo()
    {
    }

    public static ProductCombo Create(long comboGoodsId, long subGoodsId, int subGoodsQty, DateTime utcNow)
    {
        if (comboGoodsId <= 0 || subGoodsId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "套餐与子商品 ID 必须为正数。");
        }

        if (comboGoodsId == subGoodsId)
        {
            throw new BusinessException(BizErrorCode.InvalidCombo, "套餐商品不能包含自身。");
        }

        if (subGoodsQty <= 0)
        {
            throw new BusinessException(BizErrorCode.InvalidCombo, "套餐子品数量必须大于 0。");
        }

        return new ProductCombo
        {
            ComboGoodsId = comboGoodsId,
            SubGoodsId = subGoodsId,
            SubGoodsQty = subGoodsQty,
            CreatedAtUtc = utcNow
        };
    }

    /// <summary>为 P6 历史数据导入保留原始主键。</summary>
    public static ProductCombo Restore(long id, long comboGoodsId, long subGoodsId, int subGoodsQty, DateTime createdAtUtc)
    {
        var combo = Create(comboGoodsId, subGoodsId, subGoodsQty, createdAtUtc);
        combo.Id = id;
        return combo;
    }
}
