using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 商品档案（对应旧版 gms_goods，单店去租户）。金额按 scale=2、库存按 scale=3 定点存储。
/// vip_price / coupon 为旧版历史遗留字段，保留以支撑 P6 导入逐表对账，实际等级价以 SkuLevelPrice 为准。
/// </summary>
public sealed class Product
{
    public const string StatusSale = "SALE";
    public const string StatusSoldOut = "SOLD_OUT";
    public const string StatusUnShelve = "UN_SHELVE";
    public const string StatusDisabled = "DISABLED";

    public long Id { get; private set; }
    public long? BrandId { get; private set; }
    public long? CategoryId { get; private set; }
    public string Barcode { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Pinyin { get; private set; }
    public string? Pic { get; private set; }
    public string? Unit { get; private set; }
    public string? Size { get; private set; }
    public string? Description { get; private set; }
    public decimal PurchasePrice { get; private set; }
    public decimal SalePrice { get; private set; }
    public decimal VipPrice { get; private set; }
    public decimal Coupon { get; private set; }
    public decimal Stock { get; private set; }
    public long Sales { get; private set; }
    public string Status { get; private set; } = StatusSale;
    public bool IsDiscountParticipable { get; private set; }
    public string? MnemonicCode { get; private set; }
    public bool IsCombo { get; private set; }
    public decimal AvgCostPrice { get; private set; }
    public decimal LastPurchasePrice { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private Product()
    {
    }

    public static Product Create(
        long? brandId,
        long? categoryId,
        string barcode,
        string name,
        decimal purchasePrice,
        decimal salePrice,
        string? unit,
        string? size,
        string? description,
        bool isDiscountParticipable,
        bool isCombo,
        DateTime utcNow)
    {
        var product = new Product { CreatedAtUtc = utcNow, Sales = 0, Stock = 0m };
        product.Update(
            brandId, categoryId, barcode, name, purchasePrice, salePrice,
            pinyin: null, pic: null, unit, size, description,
            vipPrice: 0m, coupon: 0m, isDiscountParticipable, mnemonicCode: null, isCombo,
            avgCostPrice: 0m, lastPurchasePrice: 0m, utcNow);
        return product;
    }

    /// <summary>为 P6 历史数据导入保留原始主键、库存、销量与全量字段。</summary>
    public static Product Restore(
        long id, long? brandId, long? categoryId, string barcode, string name,
        string? pinyin, string? pic, string? unit, string? size, string? description,
        decimal purchasePrice, decimal salePrice, decimal vipPrice, decimal coupon,
        decimal stock, long sales, string status, bool isDiscountParticipable,
        string? mnemonicCode, bool isCombo, decimal avgCostPrice, decimal lastPurchasePrice,
        DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var product = new Product { Id = id, CreatedAtUtc = createdAtUtc };
        product.Update(
            brandId, categoryId, barcode, name, purchasePrice, salePrice,
            pinyin, pic, unit, size, description,
            vipPrice, coupon, isDiscountParticipable, mnemonicCode, isCombo,
            avgCostPrice, lastPurchasePrice, updatedAtUtc);
        product.Stock = PosMath.RoundHalfUp(stock, PosMath.QuantityScale);
        product.Sales = Math.Max(0, sales);
        product.Status = string.IsNullOrWhiteSpace(status) ? StatusSale : status.Trim().ToUpperInvariant();
        product.Id = id;
        return product;
    }

    public void Update(
        long? brandId,
        long? categoryId,
        string barcode,
        string name,
        decimal purchasePrice,
        decimal salePrice,
        string? pinyin,
        string? pic,
        string? unit,
        string? size,
        string? description,
        decimal vipPrice,
        decimal coupon,
        bool isDiscountParticipable,
        string? mnemonicCode,
        bool isCombo,
        decimal avgCostPrice,
        decimal lastPurchasePrice,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(barcode) || barcode.Trim().Length > 128)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品条码不能为空且不得超过 128 个字符。");
        }

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品名称不能为空且不得超过 32 个字符。");
        }

        Barcode = barcode.Trim();
        Name = name.Trim();
        BrandId = brandId;
        CategoryId = categoryId;
        PurchasePrice = RequireNonNegative(purchasePrice, "进价");
        SalePrice = RequireNonNegative(salePrice, "售价");
        VipPrice = RequireNonNegative(vipPrice, "会员价");
        Coupon = RequireNonNegative(coupon, "用券额度");
        AvgCostPrice = RequireNonNegative(avgCostPrice, "加权平均成本价");
        LastPurchasePrice = RequireNonNegative(lastPurchasePrice, "最后采购价");
        Pinyin = NormalizeOptional(pinyin, 255);
        Pic = NormalizeOptional(pic, 128);
        Unit = NormalizeOptional(unit, 16);
        Size = NormalizeOptional(size, 32);
        Description = NormalizeOptional(description, 255);
        // DEF-006: 未显式提供助记码时自动按商品名称提取拼音首字母
        var resolvedMnemonic = string.IsNullOrWhiteSpace(mnemonicCode)
            ? ChinesePinyinHelper.GetInitials(Name, 50)
            : mnemonicCode;
        MnemonicCode = NormalizeOptional(resolvedMnemonic, 50);
        IsDiscountParticipable = isDiscountParticipable;
        IsCombo = isCombo;
        UpdatedAtUtc = utcNow;
    }

    public void SetStatus(string status, DateTime utcNow)
    {
        var normalized = (status ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized is not (StatusSale or StatusSoldOut or StatusUnShelve or StatusDisabled))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "商品状态只能为在售（SALE）、售罄（SOLD_OUT）、下架（UN_SHELVE）或停用（DISABLED）。");
        }

        Status = normalized;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>入库：按旧版 WMA 公式重算加权平均成本，并更新最后采购价与库存。</summary>
    public decimal ApplyInbound(decimal qty, decimal price, DateTime utcNow)
    {
        if (qty <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "入库数量必须大于 0。");
        }

        var cost = PosMath.RoundHalfUp(price, PosMath.MoneyScale);
        if (cost < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "进价不能为负数。");
        }

        var newAvg = Stock > 0m
            ? PosMath.RoundHalfUp((AvgCostPrice * Stock + cost * qty) / (Stock + qty), PosMath.MoneyScale)
            : cost;
        Stock = PosMath.RoundHalfUp(Stock + qty, PosMath.QuantityScale);
        AvgCostPrice = newAvg;
        LastPurchasePrice = cost;
        if (Status is StatusDisabled or StatusSoldOut)
        {
            Status = StatusSale;
        }

        UpdatedAtUtc = utcNow;
        return newAvg;
    }

    /// <summary>按差额直接覆盖库存（盘点/手工调整共用），差额可为负但结果不得为负。</summary>
    public void ApplyStockDelta(decimal delta, DateTime utcNow)
    {
        var next = PosMath.RoundHalfUp(Stock + delta, PosMath.QuantityScale);
        if (next < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "库存不足，无法扣减。");
        }

        Stock = next;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>手工改库存（D-024：必须写流水）：直接设置目标库存，成本价不变。</summary>
    public void SetStockManually(decimal targetStock, DateTime utcNow)
    {
        var next = PosMath.RoundHalfUp(targetStock, PosMath.QuantityScale);
        if (next < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "库存不能为负数。");
        }

        Stock = next;
        UpdatedAtUtc = utcNow;
    }

    private static decimal RequireNonNegative(decimal value, string label)
    {
        var normalized = PosMath.RoundHalfUp(value, PosMath.MoneyScale);
        if (normalized < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{label}不能为负数。");
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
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
