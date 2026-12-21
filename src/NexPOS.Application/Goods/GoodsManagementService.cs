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

    public GoodsManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<GoodsManagementService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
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
                    p.Barcode, p.Name, p.Unit, p.Size, p.PurchasePrice, p.SalePrice, p.Stock, p.Status, p.IsCombo, p.IsDiscountParticipable))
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
                    (p.MnemonicCode ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            return query.OrderBy(x => x.Barcode, StringComparer.Ordinal)
                .Select(p => new ProductView(
                    p.Id, p.BrandId, null, p.CategoryId, null, p.Barcode, p.Name, p.Unit, p.Size,
                    p.PurchasePrice, p.SalePrice, p.Stock, p.Status, p.IsCombo, p.IsDiscountParticipable))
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
                category.Update(request.Name, request.Icon, DateTime.UtcNow);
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

                product.Update(
                    request.BrandId, request.CategoryId, request.Barcode, request.Name,
                    request.PurchasePrice, request.SalePrice, pinyin: null, pic: null,
                    request.Unit, request.Size, request.Description,
                    vipPrice: 0m, coupon: 0m, request.IsDiscountParticipable,
                    mnemonicCode: null, request.IsCombo, avgCostPrice: 0m, lastPurchasePrice: 0m,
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
                if (combos.Any(c => c.ComboGoodsId == id || c.SubGoodsId == id))
                {
                    throw new BusinessException(BizErrorCode.GoodInUse, "商品被组合套餐引用，不能删除。");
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
                if (await session.FindProductByIdAsync(skuId, token) is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");
                }

                var existing = await session.FindLevelPriceAsync(skuId, request.LevelCode.Trim().ToUpperInvariant(), token);
                if (existing is not null)
                {
                    existing.Update(request.LevelCode, request.MemberPrice, request.MemberCoupon, DateTime.UtcNow);
                }
                else
                {
                    await session.AddLevelPriceAsync(
                        SkuLevelPrice.Create(skuId, request.LevelCode, request.MemberPrice, request.MemberCoupon, DateTime.UtcNow), token);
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

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
