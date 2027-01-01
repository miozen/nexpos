using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Goods.Services;

/// <summary>商品元数据子服务：会员等级字典、品牌与品牌定价策略、分类树。</summary>
internal sealed class GoodsMetaService(
    IPersistenceSessionFactory sessionFactory,
    IWriteCoordinator writeCoordinator,
    CurrentUserSession currentUser,
    ILogger logger)
{
    public Task<List<MemberLevelView>> ListMemberLevelsAsync(CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsView);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                logger.LogInformation("新增会员等级成功。LevelCode={LevelCode}", code);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var level = await session.FindMemberLevelByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "会员等级不存在。");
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

    public Task SetBrandPricingAsync(long brandId, SetBrandPricingRequest request, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var brand = await session.FindProductBrandByIdAsync(brandId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不存在。");
                brand.SetPricingPolicy(request.CouponEnabled, request.LevelCodes, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                logger.LogInformation("品牌定价策略已更新。BrandId={BrandId}, CouponEnabled={CouponEnabled}", brandId, request.CouponEnabled);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task<long> AddBrandAsync(CreateProductBrandRequest request, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var brand = ProductBrand.Create(request.Name, request.Logo, request.Description, DateTime.UtcNow);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                logger.LogInformation("新增商品品牌成功。BrandId={BrandId}, Name={Name}", brand.Id, brand.Name);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                logger.LogInformation("删除商品品牌成功。BrandId={BrandId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task<long> AddCategoryAsync(CreateProductCategoryRequest request, CancellationToken ct = default)
    {
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        var category = ProductCategory.Create(request.ParentId, request.Name, request.Icon, DateTime.UtcNow);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                await ValidateParentAsync(session, category.ParentId, token);
                var allCategories = await session.ListProductCategoriesAsync(token);
                if (allCategories.Any(c => string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "商品类别已存在。");
                }

                await session.AddProductCategoryAsync(category, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                logger.LogInformation("新增商品分类成功。CategoryId={CategoryId}, Name={Name}", category.Id, category.Name);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
        currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        return writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(token);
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
                logger.LogInformation("删除商品分类成功。CategoryId={CategoryId}", id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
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

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
