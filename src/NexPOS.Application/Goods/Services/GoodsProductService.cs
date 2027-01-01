using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Goods.Services;

/// <summary>商品与组合套餐子服务：商品目录查询、搜索、CRUD、状态变更、套餐配方与媒体图片导入。</summary>
internal sealed class GoodsProductService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession currentUser,
    ILogger logger,
    IBackupService? backupService)
{
    public Task<GoodsCatalogView> GetCatalogAsync(CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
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

    public Task<long> AddProductAsync(CreateProductRequest request, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var product = Product.Create(
            request.BrandId, request.CategoryId, request.Barcode, request.Name,
            request.PurchasePrice, request.SalePrice, request.Unit, request.Size, request.Description,
            request.IsDiscountParticipable, request.IsCombo, DateTime.UtcNow);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                await GoodsPriceMatrixService.WriteLevelPricesAsync(session, product, request.LevelPrices, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                logger.LogInformation("新增商品成功。ProductId={ProductId}, Barcode={Barcode}", product.Id, product.Barcode);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                await GoodsPriceMatrixService.WriteLevelPricesAsync(session, product, request.LevelPrices, token);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "商品不存在。");
                var combos = await session.ListProductCombosAsync(token);
                if (combos.Any(c => c.SubGoodsId == id && c.ComboGoodsId != id))
                {
                    throw new BusinessException(BizErrorCode.GoodInUse, "商品仍被其他套餐引用，请先调整套餐配方。");
                }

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
                logger.LogInformation("删除商品成功。ProductId={ProductId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task AddComboItemAsync(long comboGoodsId, long subGoodsId, int subGoodsQty, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        var combo = ProductCombo.Create(comboGoodsId, subGoodsId, subGoodsQty, DateTime.UtcNow);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                logger.LogInformation("新增套餐子品成功。ComboGoodsId={ComboGoodsId}, SubGoodsId={SubGoodsId}", comboGoodsId, subGoodsId);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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

    public string ImportMediaImage(string sourceFilePath, string subFolder = "goods")
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        if (backupService is null)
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
        var targetDir = Path.Combine(backupService.AssetsDirectoryPath, safeFolder);
        Directory.CreateDirectory(targetDir);
        var fileName = $"{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..24] + ext;
        var destPath = Path.Combine(targetDir, fileName);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return Path.Combine(safeFolder, fileName).Replace('\\', '/');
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
        await using var session = await sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
