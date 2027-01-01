using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods.Services;
using NexPOS.Application.System;

namespace NexPOS.Application.Goods;

/// <summary>
/// 商品资料域统一门面（Facade）：对外保持完整契约与 DI 兼容性，内部委托至元数据、商品套餐、等级价矩阵与导入导出四个高内聚子服务。
/// </summary>
public sealed class GoodsManagementService
{
    private readonly GoodsMetaService _meta;
    private readonly GoodsProductService _products;
    private readonly GoodsPriceMatrixService _priceMatrix;
    private readonly GoodsImportExportService _importExport;

    public GoodsManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<GoodsManagementService> logger,
        IBackupService? backupService = null)
    {
        _meta = new GoodsMetaService(sessionFactory, writeCoordinator, currentUser, logger);
        _products = new GoodsProductService(sessionFactory, writeCoordinator, currentUser, logger, backupService);
        _priceMatrix = new GoodsPriceMatrixService(sessionFactory, writeCoordinator, currentUser);
        _importExport = new GoodsImportExportService(sessionFactory, writeCoordinator, currentUser, logger);
    }

    // ---------- 查询 ----------

    public Task<GoodsCatalogView> GetCatalogAsync(CancellationToken ct = default)
        => _products.GetCatalogAsync(ct);

    public Task<List<ProductView>> SearchProductsAsync(string keyword, CancellationToken ct = default)
        => _products.SearchProductsAsync(keyword, ct);

    public Task<List<ProductComboItemView>> GetComboItemsAsync(long comboGoodsId, CancellationToken ct = default)
        => _products.GetComboItemsAsync(comboGoodsId, ct);

    public Task<List<LevelPriceView>> GetLevelPricesAsync(long skuId, CancellationToken ct = default)
        => _priceMatrix.GetLevelPricesAsync(skuId, ct);

    // ---------- 会员等级字典 ----------

    public Task<List<MemberLevelView>> ListMemberLevelsAsync(CancellationToken ct = default)
        => _meta.ListMemberLevelsAsync(ct);

    public Task<long> UpsertMemberLevelAsync(UpsertMemberLevelRequest request, CancellationToken ct = default)
        => _meta.UpsertMemberLevelAsync(request, ct);

    public Task SetMemberLevelEnabledAsync(long id, bool enabled, CancellationToken ct = default)
        => _meta.SetMemberLevelEnabledAsync(id, enabled, ct);

    public Task RemoveMemberLevelAsync(long id, CancellationToken ct = default)
        => _meta.RemoveMemberLevelAsync(id, ct);

    // ---------- 品牌 ----------

    public Task SetBrandPricingAsync(long brandId, SetBrandPricingRequest request, CancellationToken ct = default)
        => _meta.SetBrandPricingAsync(brandId, request, ct);

    public Task<PriceMatrixContext> GetPriceMatrixContextAsync(long? brandId, long? productId, CancellationToken ct = default)
        => _priceMatrix.GetPriceMatrixContextAsync(brandId, productId, ct);

    public Task<long> AddBrandAsync(CreateProductBrandRequest request, CancellationToken ct = default)
        => _meta.AddBrandAsync(request, ct);

    public Task UpdateBrandAsync(long id, UpdateProductBrandRequest request, CancellationToken ct = default)
        => _meta.UpdateBrandAsync(id, request, ct);

    public Task RemoveBrandAsync(long id, CancellationToken ct = default)
        => _meta.RemoveBrandAsync(id, ct);

    // ---------- 分类 ----------

    public Task<long> AddCategoryAsync(CreateProductCategoryRequest request, CancellationToken ct = default)
        => _meta.AddCategoryAsync(request, ct);

    public Task UpdateCategoryAsync(long id, UpdateProductCategoryRequest request, CancellationToken ct = default)
        => _meta.UpdateCategoryAsync(id, request, ct);

    public Task RemoveCategoryAsync(long id, CancellationToken ct = default)
        => _meta.RemoveCategoryAsync(id, ct);

    // ---------- 商品 ----------

    public Task<long> AddProductAsync(CreateProductRequest request, CancellationToken ct = default)
        => _products.AddProductAsync(request, ct);

    public Task UpdateProductAsync(long id, UpdateProductRequest request, CancellationToken ct = default)
        => _products.UpdateProductAsync(id, request, ct);

    public Task SetProductStatusAsync(long id, string status, CancellationToken ct = default)
        => _products.SetProductStatusAsync(id, status, ct);

    public Task RemoveProductAsync(long id, CancellationToken ct = default)
        => _products.RemoveProductAsync(id, ct);

    // ---------- 组合套餐 ----------

    public Task AddComboItemAsync(long comboGoodsId, long subGoodsId, int subGoodsQty, CancellationToken ct = default)
        => _products.AddComboItemAsync(comboGoodsId, subGoodsId, subGoodsQty, ct);

    public Task RemoveComboItemAsync(long comboItemId, CancellationToken ct = default)
        => _products.RemoveComboItemAsync(comboItemId, ct);

    // ---------- 等级价矩阵 ----------

    public Task UpsertLevelPriceAsync(long skuId, UpsertLevelPriceRequest request, CancellationToken ct = default)
        => _priceMatrix.UpsertLevelPriceAsync(skuId, request, ct);

    public Task RemoveLevelPriceAsync(long priceId, CancellationToken ct = default)
        => _priceMatrix.RemoveLevelPriceAsync(priceId, ct);

    // ---------- 媒体与 Excel 导入导出 ----------

    public string ImportMediaImage(string sourceFilePath, string subFolder = "goods")
        => _products.ImportMediaImage(sourceFilePath, subFolder);

    public Task<GoodsExportView> BuildExportTemplateAsync(CancellationToken ct = default)
        => _importExport.BuildExportTemplateAsync(ct);

    public Task<GoodsExportView> ExportGoodsAsync(CancellationToken ct = default)
        => _importExport.ExportGoodsAsync(ct);

    public Task<GoodsImportResult> ImportGoodsAsync(IReadOnlyList<GoodsImportRow> rows, CancellationToken ct = default)
        => _importExport.ImportGoodsAsync(rows, ct);
}
