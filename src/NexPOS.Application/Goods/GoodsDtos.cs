namespace NexPOS.Application.Goods;

public sealed record ProductBrandView(
    long Id,
    string Name,
    string? Logo,
    string? Description,
    int GoodsCount,
    bool CouponEnabled,
    string LevelCodes);

public sealed record MemberLevelView(
    long Id,
    string LevelCode,
    string DisplayName,
    int SortOrder,
    bool Enabled);

public sealed record UpsertMemberLevelRequest(
    string LevelCode,
    string DisplayName,
    int SortOrder,
    bool Enabled);

public sealed record SetBrandPricingRequest(bool CouponEnabled, string? LevelCodes);

public sealed record ProductCategoryView(
    long Id,
    long ParentId,
    string Name,
    string? Icon,
    int GoodsCount);

public sealed record ProductView(
    long Id,
    long? BrandId,
    string? BrandName,
    long? CategoryId,
    string? CategoryName,
    string Barcode,
    string Name,
    string? Unit,
    string? Size,
    decimal PurchasePrice,
    decimal SalePrice,
    decimal Stock,
    string Status,
    bool IsCombo,
    bool IsDiscountParticipable);

public sealed record ProductComboItemView(
    long Id,
    long ComboGoodsId,
    long SubGoodsId,
    string SubGoodsName,
    int SubGoodsQty);

public sealed record LevelPriceView(
    long Id,
    long SkuId,
    string LevelCode,
    decimal MemberPrice,
    decimal MemberCoupon,
    bool CouponEffective);

public sealed record GoodsCatalogView(
    IReadOnlyList<ProductBrandView> Brands,
    IReadOnlyList<ProductCategoryView> Categories,
    IReadOnlyList<ProductView> Products);

public sealed record CreateProductBrandRequest(string Name, string? Logo, string? Description);
public sealed record UpdateProductBrandRequest(string Name, string? Logo, string? Description);
public sealed record CreateProductCategoryRequest(long ParentId, string Name, string? Icon);
public sealed record UpdateProductCategoryRequest(string Name, string? Icon);

public sealed record LevelPriceInput(string LevelCode, decimal MemberPrice, decimal MemberCoupon);

public sealed record CreateProductRequest(
    long? BrandId,
    long? CategoryId,
    string Barcode,
    string Name,
    decimal PurchasePrice,
    decimal SalePrice,
    string? Unit,
    string? Size,
    string? Description,
    bool IsDiscountParticipable,
    bool IsCombo,
    IReadOnlyList<LevelPriceInput>? LevelPrices = null);

public sealed record UpdateProductRequest(
    long? BrandId,
    long? CategoryId,
    string Barcode,
    string Name,
    decimal PurchasePrice,
    decimal SalePrice,
    string? Unit,
    string? Size,
    string? Description,
    bool IsDiscountParticipable,
    bool IsCombo,
    string Status,
    IReadOnlyList<LevelPriceInput>? LevelPrices = null);

/// <summary>商品编辑弹窗的矩阵上下文：品牌开放等级 + 该商品已有等级价/券额。</summary>
public sealed record PriceMatrixContext(
    bool CouponEnabled,
    IReadOnlyList<MemberLevelView> OpenLevels,
    IReadOnlyDictionary<string, LevelPriceView> ExistingPrices);

public sealed record UpsertLevelPriceRequest(string LevelCode, decimal MemberPrice, decimal MemberCoupon);
