using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Goods;

/// <summary>
/// 商品资料域用例：品牌、分类树、商品档案、组合套餐与会员等级价矩阵。
/// 所有入口先做 Application 层权限校验，界面仅做展示控制。
/// </summary>
public sealed class GoodsManagementService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<GoodsManagementService> _logger;
    private readonly IBackupService? _backupService;

    public GoodsManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<GoodsManagementService> logger,
        IBackupService? backupService = null)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
        _backupService = backupService;
    }

    // ---------- 查询 ----------

    public Task<GoodsCatalogView> GetCatalogAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var brands = await session.ListProductBrandsAsync(ct);
            var categories = await session.ListProductCategoriesAsync(ct);
            var products = await session.ListProductsAsync(ct);

            var brandById = brands.ToDictionary(x => x.Id);
            var categoryById = categories.ToDictionary(x => x.Id);

            var brandViews = brands
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .Select(b => new ProductBrandView(
                    b.Id, b.Name, b.Logo, b.Description, products.Count(p => p.BrandId == b.Id),
                    b.CouponEnabled, b.LevelCodes))
                .ToList();
            var categoryViews = categories
                .OrderBy(x => x.ParentId).ThenBy(x => x.Name, StringComparer.Ordinal)
                .Select(c => new ProductCategoryView(
                    c.Id, c.ParentId, c.Name, c.Icon, products.Count(p => p.CategoryId == c.Id)))
                .ToList();
            var productViews = products
                .OrderBy(x => x.Barcode, StringComparer.Ordinal)
                .Select(p => new ProductView(
                    p.Id, p.BrandId, p.BrandId.HasValue && brandById.TryGetValue(p.BrandId.Value, out var b) ? b.Name : null,
                    p.CategoryId, p.CategoryId.HasValue && categoryById.TryGetValue(p.CategoryId.Value, out var c) ? c.Name : null,
                    p.Barcode, p.Name, p.Unit, p.Size, p.PurchasePrice, p.SalePrice, p.Stock, p.Status, p.IsCombo, p.IsDiscountParticipable, p.Description,
                    string.IsNullOrWhiteSpace(p.MnemonicCode) ? ChinesePinyinHelper.GetInitials(p.Name, 50) : p.MnemonicCode))
                .ToList();

            return new GoodsCatalogView(brandViews, categoryViews, productViews);
        }, ct);
    }

    public Task<List<ProductView>> SearchProductsAsync(string keyword, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        var term = (keyword ?? string.Empty).Trim();
        return ReadAsync(async session =>
        {
            var products = await session.ListProductsAsync(ct);
            var query = products.AsEnumerable();
            if (term.Length > 0)
            {
                query = query.Where(p =>
                    p.Barcode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (p.Pinyin ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (p.MnemonicCode ?? ChinesePinyinHelper.GetInitials(p.Name, 50) ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            return query.OrderBy(x => x.Barcode, StringComparer.Ordinal)
                .Select(p => new ProductView(
                    p.Id, p.BrandId, null, p.CategoryId, null, p.Barcode, p.Name, p.Unit, p.Size,
                    p.PurchasePrice, p.SalePrice, p.Stock, p.Status, p.IsCombo, p.IsDiscountParticipable, p.Description,
                    string.IsNullOrWhiteSpace(p.MnemonicCode) ? ChinesePinyinHelper.GetInitials(p.Name, 50) : p.MnemonicCode))
                .ToList();
        }, ct);
    }

    public Task<List<ProductComboItemView>> GetComboItemsAsync(long comboGoodsId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var combos = await session.ListCombosByGoodsIdAsync(comboGoodsId, ct);
            var products = await session.ListProductsAsync(ct);
            var nameById = products.ToDictionary(x => x.Id, x => x.Name);
            return combos.OrderBy(x => x.SubGoodsId)
                .Select(x => new ProductComboItemView(
                    x.Id, x.ComboGoodsId, x.SubGoodsId,
                    nameById.TryGetValue(x.SubGoodsId, out var name) ? name : "（已删除）", x.SubGoodsQty))
                .ToList();
        }, ct);
    }

    public Task<List<LevelPriceView>> GetLevelPricesAsync(long skuId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var prices = await session.ListLevelPricesBySkuAsync(skuId, ct);
            var product = await session.FindProductByIdAsync(skuId, ct);
            var couponEffective = await IsBrandCouponEnabledAsync(session, product?.BrandId, ct);
            return prices.OrderBy(x => x.LevelCode, StringComparer.Ordinal)
                .Select(x => new LevelPriceView(x.Id, x.SkuId, x.LevelCode, x.MemberPrice, x.MemberCoupon, couponEffective))
                .ToList();
        }, ct);
    }

    // ---------- 会员等级字典 ----------

    public Task<List<MemberLevelView>> ListMemberLevelsAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var levels = await session.ListMemberLevelsAsync(ct);
            return levels.OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .Select(x => new MemberLevelView(x.Id, x.LevelCode, x.DisplayName, x.SortOrder, x.Enabled))
                .ToList();
        }, ct);
    }

    public Task<long> UpsertMemberLevelAsync(UpsertMemberLevelRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var code = request.LevelCode.Trim().ToUpperInvariant();
                var existing = await session.FindMemberLevelByCodeAsync(code, token);
                if (existing is not null)
                {
                    existing.Update(code, request.DisplayName, request.SortOrder, request.Enabled, DateTime.UtcNow);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return existing.Id;
                }

                var level = MemberLevel.Create(code, request.DisplayName, request.SortOrder, request.Enabled, DateTime.UtcNow);
                await session.AddMemberLevelAsync(level, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增会员等级成功。LevelCode={LevelCode}", code);
                return level.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task SetMemberLevelEnabledAsync(long id, bool enabled, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var level = await session.FindMemberLevelByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级不存在。");
                level.SetEnabled(enabled, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveMemberLevelAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var level = await session.FindMemberLevelByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级不存在。");
                // 若已被任何品牌开放或已有等级价引用，禁止删除
                var brands = await session.ListProductBrandsAsync(token);
                if (brands.Any(b => b.GetOpenLevels().Contains(level.LevelCode, StringComparer.Ordinal)))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "该等级已被品牌开放，不能删除。");
                }

                var prices = await session.ListSkuLevelPricesAsync(token);
                if (prices.Any(p => p.LevelCode == level.LevelCode))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "该等级已有商品价格配置，不能删除。");
                }

                await session.RemoveMemberLevelAsync(level, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 品牌 ----------

    public Task SetBrandPricingAsync(long brandId, SetBrandPricingRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var brand = await session.FindProductBrandByIdAsync(brandId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
                brand.SetPricingPolicy(request.CouponEnabled, request.LevelCodes, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("品牌定价策略已更新。BrandId={BrandId}, CouponEnabled={CouponEnabled}", brandId, request.CouponEnabled);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>商品编辑弹窗的矩阵上下文：品牌开放等级 + 已有等级价/券额。</summary>
    public Task<PriceMatrixContext> GetPriceMatrixContextAsync(long? brandId, long? productId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            if (brandId is null)
            {
                return new PriceMatrixContext(false, Array.Empty<MemberLevelView>(), new Dictionary<string, LevelPriceView>());
            }

            var brand = await session.FindProductBrandByIdAsync(brandId.Value, ct)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
            var openCodes = brand.GetOpenLevels().ToHashSet(StringComparer.Ordinal);
            var allLevels = await session.ListMemberLevelsAsync(ct);
            var openLevels = allLevels
                .Where(x => x.Enabled && openCodes.Contains(x.LevelCode))
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .Select(x => new MemberLevelView(x.Id, x.LevelCode, x.DisplayName, x.SortOrder, x.Enabled))
                .ToList();

            var existing = new Dictionary<string, LevelPriceView>(StringComparer.Ordinal);
            if (productId.HasValue)
            {
                var prices = await session.ListLevelPricesBySkuAsync(productId.Value, ct);
                foreach (var p in prices.Where(p => openCodes.Contains(p.LevelCode)))
                {
                    existing[p.LevelCode] = new LevelPriceView(
                        p.Id, p.SkuId, p.LevelCode, p.MemberPrice, p.MemberCoupon, brand.CouponEnabled);
                }
            }

            return new PriceMatrixContext(brand.CouponEnabled, openLevels, existing);
        }, ct);
    }

    public Task<long> AddBrandAsync(CreateProductBrandRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var brand = ProductBrand.Create(request.Name, request.Logo, request.Description, DateTime.UtcNow);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                if (await session.FindProductBrandByNameAsync(brand.Name, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.DuplicateBrand, "品牌名称已存在。");
                }

                await session.AddProductBrandAsync(brand, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增商品品牌成功。BrandId={BrandId}, Name={Name}", brand.Id, brand.Name);
                return brand.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateBrandAsync(long id, UpdateProductBrandRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var brand = await session.FindProductBrandByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
                var duplicate = await session.FindProductBrandByNameAsync(request.Name.Trim(), token);
                if (duplicate is not null && duplicate.Id != id)
                {
                    throw new BusinessException(BizErrorCode.DuplicateBrand, "品牌名称已存在。");
                }

                brand.Update(request.Name, request.Logo, request.Description, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveBrandAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var brand = await session.FindProductBrandByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
                var products = await session.ListProductsAsync(token);
                if (products.Any(p => p.BrandId == id))
                {
                    throw new BusinessException(BizErrorCode.BrandInUse, "品牌下仍有商品，不能删除。");
                }

                await session.RemoveProductBrandAsync(brand, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("删除商品品牌成功。BrandId={BrandId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 分类 ----------

    public Task<long> AddCategoryAsync(CreateProductCategoryRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var category = ProductCategory.Create(request.ParentId, request.Name, request.Icon, DateTime.UtcNow);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                await ValidateParentAsync(session, category.ParentId, token);
                // DEF-005: 校验分类名称唯一（对齐旧版 GmsGoodsCategoryServiceImpl）
                var allCategories = await session.ListProductCategoriesAsync(token);
                if (allCategories.Any(c => string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "商品类别已存在。");
                }

                await session.AddProductCategoryAsync(category, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增商品分类成功。CategoryId={CategoryId}, Name={Name}", category.Id, category.Name);
                return category.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateCategoryAsync(long id, UpdateProductCategoryRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var category = await session.FindProductCategoryByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "分类不存在。");
                var cleanName = (request.Name ?? string.Empty).Trim();
                var allCategories = await session.ListProductCategoriesAsync(token);
                if (allCategories.Any(c => c.Id != id && string.Equals(c.Name, cleanName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "商品类别已存在。");
                }

                category.Update(cleanName, request.Icon, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveCategoryAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var category = await session.FindProductCategoryByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "分类不存在。");
                var categories = await session.ListProductCategoriesAsync(token);
                if (categories.Any(c => c.ParentId == id))
                {
                    throw new BusinessException(BizErrorCode.CategoryHasChildren, "该分类下仍有子分类，不能删除。");
                }

                var products = await session.ListProductsAsync(token);
                if (products.Any(p => p.CategoryId == id))
                {
                    throw new BusinessException(BizErrorCode.CategoryInUse, "分类下仍有商品，不能删除。");
                }

                await session.RemoveProductCategoryAsync(category, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("删除商品分类成功。CategoryId={CategoryId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 商品 ----------

    public Task<long> AddProductAsync(CreateProductRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var product = Product.Create(
            request.BrandId, request.CategoryId, request.Barcode, request.Name,
            request.PurchasePrice, request.SalePrice, request.Unit, request.Size, request.Description,
            request.IsDiscountParticipable, request.IsCombo, DateTime.UtcNow);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                await ValidateProductRefsAsync(session, product, token);
                if (await session.FindProductByBarcodeAsync(product.Barcode, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.DuplicateBarcode, "商品条码已存在。");
                }

                await session.AddProductAsync(product, token);
                await session.SaveChangesAsync(token);
                // 品牌开放等级 + 价券矩阵与商品同事务写入，避免半截商品档案。
                await WriteLevelPricesAsync(session, product, request.LevelPrices, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增商品成功。ProductId={ProductId}, Barcode={Barcode}", product.Id, product.Barcode);
                return product.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateProductAsync(long id, UpdateProductRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");
                var duplicate = await session.FindProductByBarcodeAsync(request.Barcode.Trim(), token);
                if (duplicate is not null && duplicate.Id != id)
                {
                    throw new BusinessException(BizErrorCode.DuplicateBarcode, "商品条码已存在。");
                }

                // DEF-001: 保留原加权平均成本、最后采购价、图片、拼音、助记码及历史兼容字段，禁止编辑商品时清零。
                // DEF-004: 套餐防降级守卫（旧版 GmsGoodsServiceImpl.update：曾经是套餐永远是套餐）。
                var effectiveIsCombo = product.IsCombo ? true : request.IsCombo;
                product.Update(
                    request.BrandId, request.CategoryId, request.Barcode, request.Name,
                    request.PurchasePrice, request.SalePrice, pinyin: product.Pinyin, pic: product.Pic,
                    request.Unit, request.Size, request.Description,
                    vipPrice: product.VipPrice, coupon: product.Coupon, request.IsDiscountParticipable,
                    mnemonicCode: null, effectiveIsCombo,
                    avgCostPrice: product.AvgCostPrice, lastPurchasePrice: product.LastPurchasePrice,
                    DateTime.UtcNow);
                product.SetStatus(request.Status, DateTime.UtcNow);
                await ValidateProductRefsAsync(session, product, token);
                await WriteLevelPricesAsync(session, product, request.LevelPrices, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task SetProductStatusAsync(long id, string status, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");
                product.SetStatus(status, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveProductAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");
                var combos = await session.ListProductCombosAsync(token);
                // DEF-004: 对齐旧版仅拦截被其他套餐引用的子商品；删除套餐自身时级联清理其配方明细
                if (combos.Any(c => c.SubGoodsId == id && c.ComboGoodsId != id))
                {
                    throw new BusinessException(BizErrorCode.GoodInUse, "商品仍被其他套餐引用，请先调整套餐配方。");
                }

                // STAB-16: 拦截已被订单或会员寄存/权益提货引用的商品被硬删除，防止后续售后退款或提货永久失败
                var orderItems = await session.ListSalesOrderItemsAsync(token);
                if (orderItems.Any(i => i.GoodsId == id))
                {
                    throw new BusinessException(BizErrorCode.GoodInUse, "该商品已存在历史销售订单，禁止硬删除（请改为下架或停用）。");
                }

                var qtyRights = await session.ListMemberQuantityRightsAsync(token);
                if (qtyRights.Any(r => r.GoodsId == id))
                {
                    throw new BusinessException(BizErrorCode.GoodInUse, "该商品已关联会员寄存权益，禁止硬删除（请改为下架或停用）。");
                }

                foreach (var ownCombo in combos.Where(c => c.ComboGoodsId == id))
                {
                    await session.RemoveProductComboAsync(ownCombo, token);
                }

                var levelPrices = await session.ListLevelPricesBySkuAsync(id, token);
                foreach (var price in levelPrices)
                {
                    await session.RemoveLevelPriceAsync(price, token);
                }

                await session.RemoveProductAsync(product, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("删除商品成功。ProductId={ProductId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 组合套餐 ----------

    public Task AddComboItemAsync(long comboGoodsId, long subGoodsId, int subGoodsQty, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        var combo = ProductCombo.Create(comboGoodsId, subGoodsId, subGoodsQty, DateTime.UtcNow);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var comboProduct = await session.FindProductByIdAsync(comboGoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "套餐商品不存在。");
                var subProduct = await session.FindProductByIdAsync(subGoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "子商品不存在。");
                if (!comboProduct.IsCombo)
                {
                    throw new BusinessException(BizErrorCode.InvalidCombo, "主商品未标记为组合套餐。");
                }

                // DEF-007: 禁止将组合套餐作为其他套餐的子商品（防止嵌套套餐）
                if (subProduct.IsCombo)
                {
                    throw new BusinessException(BizErrorCode.InvalidCombo, "不允许将组合套餐作为其他套餐的子商品。");
                }

                var existing = await session.ListCombosByGoodsIdAsync(comboGoodsId, token);
                if (existing.Any(c => c.SubGoodsId == subGoodsId))
                {
                    throw new BusinessException(BizErrorCode.InvalidCombo, "该子商品已在套餐中。");
                }

                await session.AddProductComboAsync(combo, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增套餐子品成功。ComboGoodsId={ComboGoodsId}, SubGoodsId={SubGoodsId}", comboGoodsId, subGoodsId);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveComboItemAsync(long comboItemId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var item = (await session.ListProductCombosAsync(token)).FirstOrDefault(c => c.Id == comboItemId)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "套餐明细不存在。");
                await session.RemoveProductComboAsync(item, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 等级价矩阵 ----------

    public Task UpsertLevelPriceAsync(long skuId, UpsertLevelPriceRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(skuId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");

                var normalizedCode = request.LevelCode.Trim().ToUpperInvariant();
                var couponAmount = request.MemberCoupon;
                if (product.BrandId.HasValue)
                {
                    var brand = await session.FindProductBrandByIdAsync(product.BrandId.Value, token);
                    if (brand is not null)
                    {
                        var openLevels = brand.GetOpenLevels();
                        if (openLevels.Count > 0 && !openLevels.Contains(normalizedCode, StringComparer.OrdinalIgnoreCase))
                        {
                            throw new BusinessException(BizErrorCode.ValidationFailed, $"等级“{normalizedCode}”未在品牌“{brand.Name}”中开放。");
                        }

                        // 遵循 D-04：UpsertLevelPriceAsync 保留历史券额字段（由 CouponEffective 动态判定生效），仅钳制在 [0, SalePrice]
                        couponAmount = Math.Min(Math.Max(0m, couponAmount), product.SalePrice);
                    }
                }

                var existing = await session.FindLevelPriceAsync(skuId, normalizedCode, token);
                if (existing is not null)
                {
                    existing.Update(normalizedCode, request.MemberPrice, couponAmount, DateTime.UtcNow);
                }
                else
                {
                    await session.AddLevelPriceAsync(
                        SkuLevelPrice.Create(skuId, normalizedCode, request.MemberPrice, couponAmount, DateTime.UtcNow), token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("维护等级价成功。SkuId={SkuId}, LevelCode={LevelCode}", skuId, request.LevelCode);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task RemoveLevelPriceAsync(long priceId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var price = (await session.ListSkuLevelPricesAsync(token)).FirstOrDefault(x => x.Id == priceId)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "等级价记录不存在。");
                await session.RemoveLevelPriceAsync(price, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 辅助 ----------

    /// <summary>
    /// D-04：券额是否有效取决于商品所属品牌（旧版 sys_brand_config 按品牌ID绑定的 coupon_enabled），
    /// 未配置品牌按关闭处理。
    /// </summary>
    private static async Task<bool> IsBrandCouponEnabledAsync(IPersistenceSession session, long? brandId, CancellationToken ct)
    {
        if (brandId is null)
        {
            return false;
        }

        var brand = await session.FindProductBrandByIdAsync(brandId.Value, ct);
        return brand?.CouponEnabled ?? false;
    }

    /// <summary>
    /// 按旧版商品编辑弹窗的矩阵口径写入等级价：
    /// 仅允许品牌开放等级；非价+券双轨品牌券额归零；券额钳制不超过商品售价；差量新增/更新/删除。
    /// LevelPrices 为 null 表示保持原样（兼容不提交矩阵的旧调用），空集合表示清空矩阵。
    /// </summary>
    private static async Task WriteLevelPricesAsync(
        IPersistenceSession session,
        Product product,
        IReadOnlyList<LevelPriceInput>? inputs,
        CancellationToken ct)
    {
        if (inputs is null)
        {
            return;
        }

        var brand = product.BrandId.HasValue
            ? await session.FindProductBrandByIdAsync(product.BrandId.Value, ct)
            : null;
        var openCodes = brand?.GetOpenLevels().ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);

        var desired = new Dictionary<string, (decimal Price, decimal Coupon)>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var code = (input.LevelCode ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级编码不能为空。");
            }

            if (!openCodes.Contains(code))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 未在品牌开放等级中。");
            }

            if (desired.ContainsKey(code))
            {
                throw new BusinessException(BizErrorCode.DuplicateLevelPrice, $"等级 {code} 重复配置。");
            }

            var price = PosMath.RoundHalfUp(input.MemberPrice, PosMath.MoneyScale);
            if (price < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 会员价不能为负数。");
            }

            var coupon = brand?.CouponEnabled == true
                ? PosMath.RoundHalfUp(input.MemberCoupon, PosMath.MoneyScale)
                : 0m;
            if (coupon < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"等级 {code} 券额不能为负数。");
            }

            // 旧版 calcCoupon/calcPrice：券额不得超过售价，后端再做一次防守性钳制。
            if (coupon > product.SalePrice)
            {
                coupon = product.SalePrice;
            }

            desired[code] = (price, coupon);
        }

        var existing = await session.ListLevelPricesBySkuAsync(product.Id, ct);
        foreach (var item in existing.Where(item => !desired.ContainsKey(item.LevelCode)))
        {
            await session.RemoveLevelPriceAsync(item, ct);
        }

        foreach (var (code, value) in desired)
        {
            var tracked = await session.FindLevelPriceAsync(product.Id, code, ct);
            if (tracked is not null)
            {
                tracked.Update(code, value.Price, value.Coupon, DateTime.UtcNow);
            }
            else
            {
                await session.AddLevelPriceAsync(
                    SkuLevelPrice.Create(product.Id, code, value.Price, value.Coupon, DateTime.UtcNow), ct);
            }
        }
    }

    private static async Task ValidateParentAsync(IPersistenceSession session, long parentId, CancellationToken ct)
    {
        if (parentId == ProductCategory.RootParentId)
        {
            return;
        }

        if (await session.FindProductCategoryByIdAsync(parentId, ct) is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "父分类不存在。");
        }
    }

    private static async Task ValidateProductRefsAsync(IPersistenceSession session, Product product, CancellationToken ct)
    {
        if (product.BrandId is not null && await session.FindProductBrandByIdAsync(product.BrandId.Value, ct) is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
        }

        if (product.CategoryId is not null && await session.FindProductCategoryByIdAsync(product.CategoryId.Value, ct) is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "分类不存在。");
        }
    }

    // ---------- DEF-006: 媒体图片导入隔离 assets/ 目录 ----------

    public string ImportMediaImage(string sourceFilePath, string subFolder = "goods")
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        if (_backupService is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "未配置媒体资源目录。");
        }

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "所选图片文件不存在。");
        }

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp"))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "仅支持 PNG / JPG / WEBP / BMP 格式图片。");
        }

        var info = new FileInfo(sourceFilePath);
        if (info.Length > 10L * 1024 * 1024)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "单张图片大小不能超过 10 MB。");
        }

        var safeFolder = string.IsNullOrWhiteSpace(subFolder) ? "goods" : subFolder.Trim().ToLowerInvariant();
        var targetDir = Path.Combine(_backupService.AssetsDirectoryPath, safeFolder);
        Directory.CreateDirectory(targetDir);
        var fileName = $"{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..24] + ext;
        var destPath = Path.Combine(targetDir, fileName);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return Path.Combine(safeFolder, fileName).Replace('\\', '/');
    }

    // ---------- DEF-002: 商品 Excel 模板下载、矩阵批量导入与全量导出 ----------

    public Task<GoodsExportView> BuildExportTemplateAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var brands = (await session.ListProductBrandsAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var categories = (await session.ListProductCategoriesAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var levels = (await session.ListMemberLevelsAsync(ct))
                .Where(x => x.Enabled)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .ToList();

            var headers = BuildGoodsExcelHeaders(levels);
            return new GoodsExportView(
                "商品导入模板",
                headers,
                [],
                brands.Select(x => x.Name).ToList(),
                categories.Select(x => x.Name).ToList(),
                ["在售", "售罄", "下架"]);
        }, ct);
    }

    public Task<GoodsExportView> ExportGoodsAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var brands = (await session.ListProductBrandsAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var categories = (await session.ListProductCategoriesAsync(ct)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var levels = (await session.ListMemberLevelsAsync(ct))
                .Where(x => x.Enabled)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode, StringComparer.Ordinal)
                .ToList();
            var products = (await session.ListProductsAsync(ct)).OrderBy(x => x.Barcode, StringComparer.Ordinal).ToList();

            var brandById = brands.ToDictionary(x => x.Id, x => x.Name);
            var catById = categories.ToDictionary(x => x.Id, x => x.Name);
            var headers = BuildGoodsExcelHeaders(levels);
            var rows = new List<IReadOnlyList<object?>>(products.Count);

            foreach (var p in products)
            {
                var lpList = await session.ListLevelPricesBySkuAsync(p.Id, ct);
                var lpMap = lpList.ToDictionary(x => x.LevelCode, StringComparer.OrdinalIgnoreCase);
                var row = new List<object?>(headers.Count)
                {
                    p.Barcode,
                    p.Name,
                    p.BrandId.HasValue && brandById.TryGetValue(p.BrandId.Value, out var bn) ? bn : string.Empty,
                    p.CategoryId.HasValue && catById.TryGetValue(p.CategoryId.Value, out var cn) ? cn : string.Empty,
                    p.Unit ?? string.Empty,
                    p.Size ?? string.Empty,
                    p.PurchasePrice,
                    p.SalePrice,
                    FormatStatusText(p.Status),
                    p.IsDiscountParticipable ? "是" : "否",
                    p.Description ?? string.Empty
                };

                foreach (var lvl in levels)
                {
                    if (lpMap.TryGetValue(lvl.LevelCode, out var lp))
                    {
                        row.Add(lp.MemberPrice);
                        row.Add(lp.MemberCoupon);
                    }
                    else
                    {
                        row.Add(string.Empty);
                        row.Add(string.Empty);
                    }
                }

                rows.Add(row);
            }

            return new GoodsExportView(
                "商品资料导出",
                headers,
                rows,
                brands.Select(x => x.Name).ToList(),
                categories.Select(x => x.Name).ToList(),
                ["在售", "售罄", "下架"]);
        }, ct);
    }

    public Task<GoodsImportResult> ImportGoodsAsync(IReadOnlyList<GoodsImportRow> rows, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(rows);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var brands = (await session.ListProductBrandsAsync(token)).ToList();
                var brandByName = new Dictionary<string, ProductBrand>(StringComparer.OrdinalIgnoreCase);
                var brandById = new Dictionary<long, ProductBrand>();
                foreach (var b in brands)
                {
                    brandByName.TryAdd(b.Name, b);
                    brandById[b.Id] = b;
                }

                var categories = (await session.ListProductCategoriesAsync(token)).ToList();
                var catByName = new Dictionary<string, ProductCategory>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in categories) catByName.TryAdd(c.Name, c);

                var levels = await session.ListMemberLevelsAsync(token);
                var levelByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in levels)
                {
                    levelByKey.TryAdd(l.LevelCode, l.LevelCode);
                    if (!string.IsNullOrWhiteSpace(l.DisplayName))
                    {
                        levelByKey.TryAdd(l.DisplayName, l.LevelCode);
                    }
                }

                var created = 0;
                var updated = 0;
                var skipped = 0;
                var errors = new List<string>();

                for (var idx = 0; idx < rows.Count; idx++)
                {
                    var row = rows[idx];
                    var rowNo = idx + 2;
                    if (string.IsNullOrWhiteSpace(row.Barcode) || string.IsNullOrWhiteSpace(row.Name))
                    {
                        skipped++;
                        errors.Add($"第 {rowNo} 行缺少条码或商品名称，已跳过。");
                        continue;
                    }

                    if (row.PurchasePrice < 0m || row.SalePrice < 0m)
                    {
                        skipped++;
                        errors.Add($"第 {rowNo} 行（{row.Barcode}）进价或零售价为负数，已跳过。");
                        continue;
                    }

                    // 自动建档缺失品牌
                    ProductBrand? brand = null;
                    if (!string.IsNullOrWhiteSpace(row.BrandName))
                    {
                        var bn = row.BrandName.Trim();
                        if (!brandByName.TryGetValue(bn, out brand))
                        {
                            brand = ProductBrand.Create(bn, null, null, now);
                            await session.AddProductBrandAsync(brand, token);
                            await session.SaveChangesAsync(token);
                            brandByName[bn] = brand;
                            brandById[brand.Id] = brand;
                        }
                    }

                    // 自动建档缺失分类
                    ProductCategory? category = null;
                    if (!string.IsNullOrWhiteSpace(row.CategoryName))
                    {
                        var cn = row.CategoryName.Trim();
                        if (!catByName.TryGetValue(cn, out category))
                        {
                            category = ProductCategory.Create(ProductCategory.RootParentId, cn, null, now);
                            await session.AddProductCategoryAsync(category, token);
                            await session.SaveChangesAsync(token);
                            catByName[cn] = category;
                        }
                    }

                    var statusCode = ParseStatusCode(row.Status);
                    var existing = await session.FindProductByBarcodeAsync(row.Barcode.Trim(), token);
                    Product product;
                    if (existing is not null)
                    {
                        existing.Update(
                            brand?.Id ?? existing.BrandId,
                            category?.Id ?? existing.CategoryId,
                            row.Barcode,
                            row.Name,
                            row.PurchasePrice,
                            row.SalePrice,
                            existing.Pinyin,
                            existing.Pic,
                            row.Unit ?? existing.Unit,
                            row.Size ?? existing.Size,
                            row.Description ?? existing.Description,
                            existing.VipPrice,
                            existing.Coupon,
                            row.IsDiscountParticipable,
                            mnemonicCode: null,
                            existing.IsCombo,
                            existing.AvgCostPrice,
                            existing.LastPurchasePrice,
                            now);
                        if (statusCode is not null)
                        {
                            existing.SetStatus(statusCode, now);
                        }

                        product = existing;
                        updated++;
                    }
                    else
                    {
                        product = Product.Create(
                            brand?.Id,
                            category?.Id,
                            row.Barcode,
                            row.Name,
                            row.PurchasePrice,
                            row.SalePrice,
                            row.Unit,
                            row.Size,
                            row.Description,
                            row.IsDiscountParticipable,
                            isCombo: false,
                            now);
                        if (statusCode is not null)
                        {
                            product.SetStatus(statusCode, now);
                        }

                        await session.AddProductAsync(product, token);
                        await session.SaveChangesAsync(token);
                        created++;
                    }

                    // 写入/更新会员等级价矩阵（尊重有效品牌 coupon_enabled 开关：更新商品未填品牌列时继承原品牌开关）
                    if (row.LevelPrices.Count > 0)
                    {
                        var effectiveBrand = brand
                            ?? (product.BrandId.HasValue && brandById.TryGetValue(product.BrandId.Value, out var existingBrand)
                                ? existingBrand
                                : null);
                        var couponAllowed = effectiveBrand?.CouponEnabled == true;
                        foreach (var (rawKey, pair) in row.LevelPrices)
                        {
                            if (!levelByKey.TryGetValue(rawKey.Trim(), out var levelCode))
                            {
                                continue;
                            }

                            var memberPrice = PosMath.RoundHalfUp(Math.Max(0m, pair.MemberPrice), PosMath.MoneyScale);
                            var memberCoupon = couponAllowed
                                ? Math.Min(product.SalePrice, PosMath.RoundHalfUp(Math.Max(0m, pair.MemberCoupon), PosMath.MoneyScale))
                                : 0m;

                            var tracked = await session.FindLevelPriceAsync(product.Id, levelCode, token);
                            if (tracked is not null)
                            {
                                tracked.Update(levelCode, memberPrice, memberCoupon, now);
                            }
                            else
                            {
                                await session.AddLevelPriceAsync(
                                    SkuLevelPrice.Create(product.Id, levelCode, memberPrice, memberCoupon, now), token);
                            }
                        }

                        // STAB-15: 逐行刷新等级价矩阵，防止同一导入文件含重复条码时命中 uk_sku_level_price 唯一冲突
                        await session.SaveChangesAsync(token);
                    }
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("商品批量导入完成。Created={Created} Updated={Updated} Skipped={Skipped}", created, updated, skipped);
                return new GoodsImportResult(created, updated, skipped, errors);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private static List<string> BuildGoodsExcelHeaders(IReadOnlyList<MemberLevel> levels)
    {
        var headers = new List<string>
        {
            "条码", "商品名称", "品牌", "分类", "单位", "规格", "进价", "零售价", "状态", "参与满减", "描述"
        };
        foreach (var l in levels)
        {
            var label = string.IsNullOrWhiteSpace(l.DisplayName) ? l.LevelCode : l.DisplayName;
            headers.Add($"[{label}] 会员价");
            headers.Add($"[{label}] 用券额");
        }

        return headers;
    }

    private static string FormatStatusText(string status) => status.ToUpperInvariant() switch
    {
        Product.StatusSale => "在售",
        Product.StatusSoldOut => "售罄",
        Product.StatusUnShelve or Product.StatusDisabled => "下架",
        _ => status
    };

    private static string? ParseStatusCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim().ToUpperInvariant() switch
        {
            "在售" or Product.StatusSale => Product.StatusSale,
            "售罄" or Product.StatusSoldOut => Product.StatusSoldOut,
            "下架" or "停售" or "停用" or Product.StatusUnShelve => Product.StatusUnShelve,
            Product.StatusDisabled => Product.StatusDisabled,
            _ => null
        };
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
