using Microsoft.EntityFrameworkCore;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>EfPersistenceSession 分部实现：商品品牌、分类、档案、组合套餐与等级价矩阵。</summary>
internal sealed partial class EfPersistenceSession
{
    // ---- P2.2 商品资料域 ----

    public Task<List<ProductBrand>> ListProductBrandsAsync(CancellationToken ct = default)
        => _dbContext.ProductBrands.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);

    public Task<ProductBrand?> FindProductBrandByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.ProductBrands.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<ProductBrand?> FindProductBrandByNameAsync(string name, CancellationToken ct = default)
        => _dbContext.ProductBrands.FirstOrDefaultAsync(x => x.Name == name.Trim(), ct);

    public async Task AddProductBrandAsync(ProductBrand brand, CancellationToken ct = default)
        => await _dbContext.ProductBrands.AddAsync(brand, ct);

    public Task RemoveProductBrandAsync(ProductBrand brand, CancellationToken ct = default)
    {
        _dbContext.ProductBrands.Remove(brand);
        return Task.CompletedTask;
    }

    public Task<List<ProductCategory>> ListProductCategoriesAsync(CancellationToken ct = default)
        => _dbContext.ProductCategories.AsNoTracking().OrderBy(x => x.ParentId).ThenBy(x => x.Name).ToListAsync(ct);

    public Task<ProductCategory?> FindProductCategoryByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.ProductCategories.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddProductCategoryAsync(ProductCategory category, CancellationToken ct = default)
        => await _dbContext.ProductCategories.AddAsync(category, ct);

    public Task RemoveProductCategoryAsync(ProductCategory category, CancellationToken ct = default)
    {
        _dbContext.ProductCategories.Remove(category);
        return Task.CompletedTask;
    }

    public Task<List<Product>> ListProductsAsync(CancellationToken ct = default)
        => _dbContext.Products.AsNoTracking().OrderBy(x => x.Barcode).ToListAsync(ct);

    public Task<Product?> FindProductByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.Products.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<Product?> FindProductByBarcodeAsync(string barcode, CancellationToken ct = default)
        => _dbContext.Products.FirstOrDefaultAsync(x => x.Barcode == barcode.Trim(), ct);

    public async Task AddProductAsync(Product product, CancellationToken ct = default)
        => await _dbContext.Products.AddAsync(product, ct);

    public Task RemoveProductAsync(Product product, CancellationToken ct = default)
    {
        _dbContext.Products.Remove(product);
        return Task.CompletedTask;
    }

    public Task<List<ProductCombo>> ListProductCombosAsync(CancellationToken ct = default)
        => _dbContext.ProductCombos.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<ProductCombo>> ListCombosByGoodsIdAsync(long comboGoodsId, CancellationToken ct = default)
        => _dbContext.ProductCombos.AsNoTracking().Where(x => x.ComboGoodsId == comboGoodsId).OrderBy(x => x.SubGoodsId).ToListAsync(ct);

    public async Task AddProductComboAsync(ProductCombo combo, CancellationToken ct = default)
        => await _dbContext.ProductCombos.AddAsync(combo, ct);

    public Task RemoveProductComboAsync(ProductCombo combo, CancellationToken ct = default)
    {
        _dbContext.ProductCombos.Remove(combo);
        return Task.CompletedTask;
    }

    public Task<List<SkuLevelPrice>> ListSkuLevelPricesAsync(CancellationToken ct = default)
        => _dbContext.SkuLevelPrices.AsNoTracking().OrderBy(x => x.SkuId).ThenBy(x => x.LevelCode).ToListAsync(ct);

    public Task<List<SkuLevelPrice>> ListLevelPricesBySkuAsync(long skuId, CancellationToken ct = default)
        => _dbContext.SkuLevelPrices.AsNoTracking().Where(x => x.SkuId == skuId).OrderBy(x => x.LevelCode).ToListAsync(ct);

    public Task<SkuLevelPrice?> FindLevelPriceAsync(long skuId, string levelCode, CancellationToken ct = default)
        => _dbContext.SkuLevelPrices.FirstOrDefaultAsync(x => x.SkuId == skuId && x.LevelCode == levelCode.Trim().ToUpperInvariant(), ct);

    public async Task AddLevelPriceAsync(SkuLevelPrice price, CancellationToken ct = default)
        => await _dbContext.SkuLevelPrices.AddAsync(price, ct);

    public Task RemoveLevelPriceAsync(SkuLevelPrice price, CancellationToken ct = default)
    {
        _dbContext.SkuLevelPrices.Remove(price);
        return Task.CompletedTask;
    }

    public Task<List<MemberLevel>> ListMemberLevelsAsync(CancellationToken ct = default)
        => _dbContext.MemberLevels.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.LevelCode).ToListAsync(ct);

    public Task<MemberLevel?> FindMemberLevelByCodeAsync(string levelCode, CancellationToken ct = default)
        => _dbContext.MemberLevels.FirstOrDefaultAsync(x => x.LevelCode == levelCode.Trim().ToUpperInvariant(), ct);

    public Task<MemberLevel?> FindMemberLevelByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberLevels.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddMemberLevelAsync(MemberLevel level, CancellationToken ct = default)
        => await _dbContext.MemberLevels.AddAsync(level, ct);

    public Task RemoveMemberLevelAsync(MemberLevel level, CancellationToken ct = default)
    {
        _dbContext.MemberLevels.Remove(level);
        return Task.CompletedTask;
    }

}