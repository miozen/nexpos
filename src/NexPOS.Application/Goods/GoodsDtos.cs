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
    bool IsDiscountParticipable,
    string? Description = null,
    string? MnemonicCode = null);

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

/// <summary>DEF-002: 商品导入模板/全量导出视图。</summary>
public sealed record GoodsExportView(
    string SheetName,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    IReadOnlyList<string> BrandNames,
    IReadOnlyList<string> CategoryNames,
    IReadOnlyList<string> StatusNames);

/// <summary>DEF-002: 商品 Excel 批量导入行。</summary>
public sealed record GoodsImportRow(
    string Barcode,
    string Name,
    string? BrandName,
    string? CategoryName,
    string? Unit,
    string? Size,
    decimal PurchasePrice,
    decimal SalePrice,
    string? Status,
    bool IsDiscountParticipable,
    string? Description,
    IReadOnlyDictionary<string, (decimal MemberPrice, decimal MemberCoupon)> LevelPrices,
    decimal? Stock = null);

/// <summary>DEF-002: 商品 Excel 批量导入汇总结果。</summary>
public sealed record GoodsImportResult(
    int CreatedCount,
    int UpdatedCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);
