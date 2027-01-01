using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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

public sealed class EfPersistenceSessionFactory : IPersistenceSessionFactory
{
    private readonly IDbContextFactory<WanxiangDbContext> _dbContextFactory;

    public EfPersistenceSessionFactory(IDbContextFactory<WanxiangDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task<IPersistenceSession> CreateSessionAsync(CancellationToken ct = default)
    {
        var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);
        return new EfPersistenceSession(dbContext);
    }
}

internal sealed class EfPersistenceSession : IPersistenceSession
{
    private readonly WanxiangDbContext _dbContext;
    private IDbContextTransaction? _transaction;

    public EfPersistenceSession(WanxiangDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task BeginTransactionAsync(CancellationToken ct = default)
    {
        if (_transaction is not null)
        {
            return;
        }

        _transaction = await _dbContext.Database.BeginTransactionAsync(ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (_transaction is not null)
        {
            await _transaction.CommitAsync(ct);
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (_transaction is null)
        {
            return;
        }

        var tx = _transaction;
        _transaction = null;
        try
        {
            // STAB-25: 回滚必须使用 CancellationToken.None，防止已取消令牌中断回滚并掩盖原始异常
            await tx.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // 连接已断开或事务已自动回滚时不再向上抛出，避免覆盖业务 catch 块中的原始异常
        }
        finally
        {
            try { await tx.DisposeAsync(); } catch { }
        }
    }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
        => _dbContext.SaveChangesAsync(ct);

    public Task<StoreProfile?> GetPrimaryStoreProfileAsync(CancellationToken ct = default)
        => _dbContext.StoreProfiles.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    public async Task AddStoreProfileAsync(StoreProfile profile, CancellationToken ct = default)
        => await _dbContext.StoreProfiles.AddAsync(profile, ct);

    public Task<int> AdjustCashFloatAtomicallyAsync(long storeId, decimal delta, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        return _dbContext.StoreProfiles
            .Where(x => x.Id == storeId && x.CashFloatAmount + delta >= 0m)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.CashFloatAmount, x => x.CashFloatAmount + delta)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken ct = default)
        => _dbContext.AppUsers.FirstOrDefaultAsync(x => x.Username == username.ToLowerInvariant(), ct);

    public Task<AppUser?> FindUserByIdAsync(long userId, CancellationToken ct = default)
        => _dbContext.AppUsers.FirstOrDefaultAsync(x => x.Id == userId, ct);

    public Task<List<AppUser>> ListUsersAsync(CancellationToken ct = default)
        => _dbContext.AppUsers.AsNoTracking().OrderBy(x => x.Username).ToListAsync(ct);

    public async Task AddUserAsync(AppUser user, CancellationToken ct = default)
        => await _dbContext.AppUsers.AddAsync(user, ct);

    public Task RemoveUserAsync(AppUser user, CancellationToken ct = default)
    {
        _dbContext.AppUsers.Remove(user);
        return Task.CompletedTask;
    }

    public Task<Role?> FindRoleByIdAsync(long roleId, CancellationToken ct = default)
        => _dbContext.Roles.FirstOrDefaultAsync(x => x.Id == roleId, ct);

    public Task<Role?> FindRoleByCodeAsync(string roleCode, CancellationToken ct = default)
        => _dbContext.Roles.FirstOrDefaultAsync(x => x.RoleCode == roleCode.Trim().ToUpperInvariant(), ct);

    public Task<List<Role>> ListRolesAsync(CancellationToken ct = default)
        => _dbContext.Roles.AsNoTracking().OrderBy(x => x.RoleCode).ToListAsync(ct);

    public async Task AddRoleAsync(Role role, CancellationToken ct = default)
        => await _dbContext.Roles.AddAsync(role, ct);

    public Task RemoveRoleAsync(Role role, CancellationToken ct = default)
    {
        _dbContext.Roles.Remove(role);
        return Task.CompletedTask;
    }

    public Task<List<UserRole>> ListUserRolesAsync(CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().ToListAsync(ct);

    public Task<List<UserRole>> ListUserRolesByUserAsync(long userId, CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().Where(x => x.UserId == userId).ToListAsync(ct);

    public Task<List<UserRole>> ListUserRolesByRoleAsync(long roleId, CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().Where(x => x.RoleId == roleId).ToListAsync(ct);

    public async Task AddUserRoleAsync(UserRole userRole, CancellationToken ct = default)
        => await _dbContext.UserRoles.AddAsync(userRole, ct);

    public Task RemoveUserRoleAsync(UserRole userRole, CancellationToken ct = default)
    {
        _dbContext.UserRoles.Remove(userRole);
        return Task.CompletedTask;
    }

    public Task<List<RolePermission>> ListRolePermissionsAsync(CancellationToken ct = default)
        => _dbContext.RolePermissions.AsNoTracking().ToListAsync(ct);

    public Task<List<RolePermission>> ListRolePermissionsByRoleAsync(long roleId, CancellationToken ct = default)
        => _dbContext.RolePermissions.AsNoTracking().Where(x => x.RoleId == roleId).ToListAsync(ct);

    public async Task AddRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default)
        => await _dbContext.RolePermissions.AddAsync(rolePermission, ct);

    public Task RemoveRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default)
    {
        _dbContext.RolePermissions.Remove(rolePermission);
        return Task.CompletedTask;
    }

    public Task<PrintConfig?> GetPrintConfigAsync(CancellationToken ct = default)
        => _dbContext.PrintConfigs.FirstOrDefaultAsync(x => x.Id == PrintConfig.SingletonId, ct);

    public async Task AddPrintConfigAsync(PrintConfig config, CancellationToken ct = default)
        => await _dbContext.PrintConfigs.AddAsync(config, ct);

    public Task<BusinessStrategy?> GetBusinessStrategyAsync(CancellationToken ct = default)
        => _dbContext.BusinessStrategies.FirstOrDefaultAsync(x => x.Id == BusinessStrategy.SingletonId, ct);

    public async Task AddBusinessStrategyAsync(BusinessStrategy strategy, CancellationToken ct = default)
        => await _dbContext.BusinessStrategies.AddAsync(strategy, ct);

    public Task<CustomerDisplayConfig?> GetCustomerDisplayConfigAsync(CancellationToken ct = default)
        => _dbContext.CustomerDisplayConfigs.FirstOrDefaultAsync(x => x.Id == CustomerDisplayConfig.SingletonId, ct);

    public async Task AddCustomerDisplayConfigAsync(CustomerDisplayConfig config, CancellationToken ct = default)
        => await _dbContext.CustomerDisplayConfigs.AddAsync(config, ct);

    public Task<List<BrandConfig>> ListBrandConfigsAsync(CancellationToken ct = default)
        => _dbContext.BrandConfigs.AsNoTracking().OrderBy(x => x.BrandCode).ToListAsync(ct);

    public Task<BrandConfig?> FindBrandConfigByCodeAsync(string brandCode, CancellationToken ct = default)
        => _dbContext.BrandConfigs.FirstOrDefaultAsync(x => x.BrandCode == brandCode.Trim().ToUpperInvariant(), ct);

    public async Task AddBrandConfigAsync(BrandConfig config, CancellationToken ct = default)
        => await _dbContext.BrandConfigs.AddAsync(config, ct);

    public Task RemoveBrandConfigAsync(BrandConfig config, CancellationToken ct = default)
    {
        _dbContext.BrandConfigs.Remove(config);
        return Task.CompletedTask;
    }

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

    // ---- P2.4 会员档案 ----

    public Task<List<MemberProfile>> ListMembersAsync(CancellationToken ct = default)
        => _dbContext.Members.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberProfile>> FindMembersByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => _dbContext.Members.Where(x => ids.Contains(x.Id)).ToListAsync(ct);

    public Task<MemberProfile?> FindMemberByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberProfile?> FindMemberByCodeAsync(string code, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Code == code.Trim(), ct);

    public Task<MemberProfile?> FindMemberByPhoneAsync(string phone, CancellationToken ct = default)
        => _dbContext.Members.FirstOrDefaultAsync(x => x.Phone == phone.Trim(), ct);

    public async Task AddMemberAsync(MemberProfile member, CancellationToken ct = default)
        => await _dbContext.Members.AddAsync(member, ct);

    public Task<List<MemberBrandLevel>> ListMemberBrandLevelsAsync(CancellationToken ct = default)
        => _dbContext.MemberBrandLevels.AsNoTracking().OrderBy(x => x.MemberId).ThenBy(x => x.Brand).ToListAsync(ct);

    public Task<List<MemberBrandLevel>> ListMemberBrandLevelsByMemberAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberBrandLevels.AsNoTracking().Where(x => x.MemberId == memberId).OrderBy(x => x.Brand).ToListAsync(ct);

    public async Task AddMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
        => await _dbContext.MemberBrandLevels.AddAsync(level, ct);

    public Task UpdateMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
    {
        var local = _dbContext.MemberBrandLevels.Local.FirstOrDefault(x => x.Id == level.Id);
        if (local is not null && !ReferenceEquals(local, level))
        {
            _dbContext.Entry(local).CurrentValues.SetValues(level);
        }
        else
        {
            _dbContext.MemberBrandLevels.Update(level);
        }
        return Task.CompletedTask;
    }

    public Task RemoveMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default)
    {
        // STAB-15: 同一事务内先新增 SaveChanges 后再经 AsNoTracking 查出删除（如重复手机号批量导入）时，
        // 必须优先移除 ChangeTracker.Local 中已跟踪的同键实例，避免 ThrowIdentityConflict 崩溃！
        var local = _dbContext.MemberBrandLevels.Local.FirstOrDefault(x => x.Id == level.Id);
        _dbContext.MemberBrandLevels.Remove(local ?? level);
        return Task.CompletedTask;
    }

    public Task<List<MemberLog>> ListMemberLogsAsync(CancellationToken ct = default)
        => _dbContext.MemberLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddMemberLogAsync(MemberLog log, CancellationToken ct = default)
        => await _dbContext.MemberLogs.AddAsync(log, ct);

    public Task<List<MemberMerge>> ListMemberMergesAsync(CancellationToken ct = default)
        => _dbContext.MemberMerges.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<MemberMerge?> FindMemberMergeByNoAsync(string mergeNo, CancellationToken ct = default)
        => _dbContext.MemberMerges.FirstOrDefaultAsync(x => x.MergeNo == mergeNo.Trim(), ct);

    public Task<MemberMerge?> FindMemberMergeBySourceAsync(long sourceMemberId, CancellationToken ct = default)
        => _dbContext.MemberMerges.FirstOrDefaultAsync(x => x.SourceMemberId == sourceMemberId, ct);

    public async Task AddMemberMergeAsync(MemberMerge merge, CancellationToken ct = default)
        => await _dbContext.MemberMerges.AddAsync(merge, ct);

    public Task<List<MemberCoupon>> ListMemberCouponsAsync(CancellationToken ct = default)
        => _dbContext.MemberCoupons.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddMemberCouponAsync(MemberCoupon coupon, CancellationToken ct = default)
        => await _dbContext.MemberCoupons.AddAsync(coupon, ct);

    public Task<int> TransferUnusedMemberCouponsAsync(long sourceMemberId, long targetMemberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons
            .Where(x => x.MemberId == sourceMemberId && x.Status == "UNUSED")
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.MemberId, targetMemberId), ct);

    public Task<List<RechargeOrder>> ListRechargeOrdersAsync(CancellationToken ct = default)
        => _dbContext.RechargeOrders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberQuantityRight>> ListMemberQuantityRightsAsync(CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberAmountRight>> ListMemberAmountRightsAsync(CancellationToken ct = default)
        => _dbContext.MemberAmountRights.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberTargetPlan>> ListMemberTargetPlansAsync(CancellationToken ct = default)
        => _dbContext.MemberTargetPlans.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<SalesOrder>> ListSalesOrdersAsync(CancellationToken ct = default)
        => _dbContext.SalesOrders.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<SalesOrderItem>> ListSalesOrderItemsAsync(CancellationToken ct = default)
        => _dbContext.SalesOrderItems.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    // ---- P2.3 库存 / 盘点 / 流水 ----

    public Task<List<InventoryDoc>> ListInventoryDocsAsync(CancellationToken ct = default)
        => _dbContext.InventoryDocs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddInventoryDocAsync(InventoryDoc doc, CancellationToken ct = default)
        => await _dbContext.InventoryDocs.AddAsync(doc, ct);

    public Task<List<InventoryDocItem>> ListInventoryDocItemsAsync(CancellationToken ct = default)
        => _dbContext.InventoryDocItems.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddInventoryDocItemAsync(InventoryDocItem item, CancellationToken ct = default)
        => await _dbContext.InventoryDocItems.AddAsync(item, ct);

    public Task<List<StockLog>> ListStockLogsAsync(CancellationToken ct = default)
        => _dbContext.StockLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddStockLogAsync(StockLog log, CancellationToken ct = default)
        => await _dbContext.StockLogs.AddAsync(log, ct);

    public Task<List<TurnoverWarningSnapshot>> ListTurnoverWarningSnapshotsAsync(CancellationToken ct = default)
        => _dbContext.TurnoverWarningSnapshots.AsNoTracking().OrderBy(x => x.SnapshotDate).ToListAsync(ct);

    public async Task AddTurnoverWarningSnapshotAsync(TurnoverWarningSnapshot snapshot, CancellationToken ct = default)
        => await _dbContext.TurnoverWarningSnapshots.AddAsync(snapshot, ct);

    public Task<int> DeductStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(qty, PosMath.QuantityScale);
        if (scaled <= 0m)
        {
            return Task.FromResult(0);
        }
        var nowUtc = DateTime.UtcNow;
        return _dbContext.Products
            .Where(x => x.Id == goodsId && x.Stock >= scaled)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Stock, x => x.Stock - scaled)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<int> AddStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(qty, PosMath.QuantityScale);
        if (scaled <= 0m)
        {
            return Task.FromResult(0);
        }
        var nowUtc = DateTime.UtcNow;
        return _dbContext.Products
            .Where(x => x.Id == goodsId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Stock, x => x.Stock + scaled)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<int> AdjustProductSalesAtomicallyAsync(long goodsId, long delta, CancellationToken ct = default)
    {
        if (delta == 0)
        {
            return Task.FromResult(0);
        }

        return _dbContext.Products
            .Where(x => x.Id == goodsId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Sales, x => x.Sales + delta < 0 ? 0 : x.Sales + delta), ct);
    }

    public Task<TurnoverWarningSnapshot?> FindTurnoverWarningSnapshotByDateAsync(DateTime snapshotDate, CancellationToken ct = default)
    {
        var date = snapshotDate.Date;
        return _dbContext.TurnoverWarningSnapshots.FirstOrDefaultAsync(x => x.SnapshotDate == date, ct);
    }

    // ===== P3 普通收银交易闭环 =====
    public Task<SalesOrder?> FindSalesOrderByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrders.FirstOrDefaultAsync(x => x.OrderNo == orderNo, ct);

    public Task<SalesOrder?> FindSalesOrderByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.SalesOrders.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public Task<List<SalesOrderItem>> ListSalesOrderItemsByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrderItems.Where(x => x.OrderNo == orderNo).ToListAsync(ct);

    public async Task AddSalesOrderAsync(SalesOrder order, CancellationToken ct = default)
        => await _dbContext.SalesOrders.AddAsync(order, ct);

    public async Task AddSalesOrderItemAsync(SalesOrderItem item, CancellationToken ct = default)
        => await _dbContext.SalesOrderItems.AddAsync(item, ct);

    public async Task AddSalesOrderPayAsync(SalesOrderPay pay, CancellationToken ct = default)
        => await _dbContext.SalesOrderPays.AddAsync(pay, ct);

    public Task<List<SalesOrderPay>> ListSalesOrderPaysByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.SalesOrderPays.Where(x => x.OrderNo == orderNo).ToListAsync(ct);

    public Task<List<SalesOrderPay>> ListSalesOrderPaysAsync(CancellationToken ct = default)
        => _dbContext.SalesOrderPays.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddOrderLogAsync(OrderLog log, CancellationToken ct = default)
        => await _dbContext.OrderLogs.AddAsync(log, ct);

    public Task<List<OrderLog>> ListOrderLogsByOrderIdAsync(long orderId, CancellationToken ct = default)
        => _dbContext.OrderLogs.AsNoTracking()
            .Where(x => x.OrderId == orderId)
            .OrderBy(x => x.CreateTime)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

    public async Task<int> NextDocumentSequenceAsync(string prefix, string businessDate, DateTime utcNow, CancellationToken ct = default)
    {
        // 先尝试原子递增已有序列（CAS：受影响行数 > 0 即成功）
        var updated = await _dbContext.DocumentSequences
            .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.SequenceValue, x => x.SequenceValue + 1)
                .SetProperty(x => x.UpdateTime, utcNow), ct);
        if (updated > 0)
        {
            return await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .Select(x => x.SequenceValue)
                .FirstAsync(ct);
        }

        // 序列不存在：尝试插入 1；并发冲突时分离失败实体并自增重试（唯一键兜底）
        var created = DocumentSequence.Create(prefix, businessDate, 1, utcNow);
        try
        {
            await _dbContext.DocumentSequences.AddAsync(created, ct);
            await _dbContext.SaveChangesAsync(ct);
            return 1;
        }
        catch (DbUpdateException)
        {
            _dbContext.Entry(created).State = EntityState.Detached;
            await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.SequenceValue, x => x.SequenceValue + 1)
                    .SetProperty(x => x.UpdateTime, utcNow), ct);
            var existing = await _dbContext.DocumentSequences
                .Where(x => x.DocumentPrefix == prefix && x.BusinessDate == businessDate)
                .Select(x => x.SequenceValue)
                .FirstAsync(ct);
            return existing;
        }
    }

    public async Task<bool> TryInsertRefundIdempotentAsync(RefundIdempotent idem, CancellationToken ct = default)
    {
        try
        {
            await _dbContext.RefundIdempotents.AddAsync(idem, ct);
            await _dbContext.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // 主键冲突：同一请求重复退款，放弃本次操作。
            _dbContext.Entry(idem).State = EntityState.Detached;
            return false;
        }
    }

    public async Task AddMemberTransactionAsync(MemberTransaction transaction, CancellationToken ct = default)
        => await _dbContext.MemberTransactions.AddAsync(transaction, ct);

    public Task<int> AdjustMemberBalanceAtomicallyAsync(long memberId, decimal delta, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(delta, PosMath.MoneyScale);
        var nowUtc = DateTime.UtcNow;
        var query = _dbContext.Members.Where(x => x.Id == memberId && x.Balance + scaled >= 0m);
        if (scaled < 0m)
        {
            query = query.Where(x => !x.Deleted);
        }
        return query.ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.Balance, x => x.Balance + scaled)
            .SetProperty(x => x.UpdateTime, nowUtc), ct);
    }

    public Task<decimal> GetMemberBalanceAsync(long memberId, CancellationToken ct = default)
        => _dbContext.Members.Where(x => x.Id == memberId).Select(x => x.Balance).FirstOrDefaultAsync(ct);

    public Task<int> ConsumeMemberAssetAtomicallyAsync(long memberId, decimal consumeAmount, decimal couponDeduct, DateTime utcNow, CancellationToken ct = default)
    {
        var safeAmount = PosMath.RoundHalfUp(consumeAmount, PosMath.MoneyScale);
        var safeCoupon = PosMath.RoundHalfUp(couponDeduct, PosMath.MoneyScale);
        var query = _dbContext.Members.Where(x => x.Id == memberId && !x.Deleted);
        if (safeCoupon > 0m)
        {
            query = query.Where(x => x.Coupon >= safeCoupon);
        }

        return query.ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.ConsumeAmount, x => x.ConsumeAmount + safeAmount)
            .SetProperty(x => x.ConsumeTimes, x => x.ConsumeTimes + 1)
            .SetProperty(x => x.Coupon, x => x.Coupon - safeCoupon)
            .SetProperty(x => x.ConsumeCoupon, x => x.ConsumeCoupon + safeCoupon)
            .SetProperty(x => x.LastVisitTime, utcNow)
            .SetProperty(x => x.UpdateTime, utcNow), ct);
    }

    public Task<int> RestoreMemberAssetAtomicallyAsync(long memberId, decimal refundSales, decimal refundCoupon, bool increaseCancelTimes, DateTime utcNow, CancellationToken ct = default)
    {
        var safeAmount = PosMath.RoundHalfUp(refundSales, PosMath.MoneyScale);
        var safeCoupon = PosMath.RoundHalfUp(refundCoupon, PosMath.MoneyScale);
        var cancelDelta = increaseCancelTimes ? 1 : 0;

        // 防止多次部分退或折扣单退货把 ConsumeAmount / ConsumeCoupon 减为负数
        return _dbContext.Members
            .Where(x => x.Id == memberId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ConsumeAmount, x => x.ConsumeAmount > safeAmount ? x.ConsumeAmount - safeAmount : 0m)
                .SetProperty(x => x.Coupon, x => x.Coupon + safeCoupon)
                .SetProperty(x => x.ConsumeCoupon, x => x.ConsumeCoupon > safeCoupon ? x.ConsumeCoupon - safeCoupon : 0m)
                .SetProperty(x => x.CancelTimes, x => x.CancelTimes + cancelDelta)
                .SetProperty(x => x.UpdateTime, utcNow), ct);
    }

    public async Task<int> ConsumeMemberCouponsAsync(long memberId, string orderNo, int count, DateTime utcNow, long? ruleId = null, int validDays = 0, CancellationToken ct = default)
    {
        if (count <= 0)
        {
            return 0;
        }

        // DEF-025 / DEF-023：按选定 ruleId 精准核销（兼容旧调用缺省 ruleId=1），并在 validDays > 0 时过滤过期券
        var effectiveRuleId = ruleId ?? 1L;
        var query = _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.Status == "UNUSED" && x.RuleId == effectiveRuleId);
        if (validDays > 0)
        {
            var cutoff = utcNow.AddDays(-validDays);
            query = query.Where(x => x.GetTime >= cutoff);
        }

        var ids = await query
            .OrderBy(x => x.GetTime).ThenBy(x => x.Id)
            .Take(count)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (ids.Count < count)
        {
            return 0;
        }

        return await _dbContext.MemberCoupons
            .Where(x => ids.Contains(x.Id) && x.Status == "UNUSED")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "USED")
                .SetProperty(x => x.OrderNo, orderNo)
                .SetProperty(x => x.UseTime, utcNow), ct);
    }

    public async Task<int> RestoreMemberCouponsForOrderAsync(long memberId, string orderNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            return 0;
        }

        // 整单退款精确还原该订单核销的满减券（对应旧版 MemberRefundCommandService.restoreVouchers）
        return await _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.OrderNo == orderNo)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "UNUSED")
                .SetProperty(x => x.OrderNo, (string?)null)
                .SetProperty(x => x.UseTime, (DateTime?)null), ct);
    }

    public Task<int> CountUnusedMemberCouponsAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.CountAsync(x => x.MemberId == memberId && x.Status == "UNUSED", ct);

    public Task<List<ProductCombo>> ListCombosByGoodsIdsAsync(IReadOnlyCollection<long> comboGoodsIds, CancellationToken ct = default)
        => comboGoodsIds.Count == 0
            ? Task.FromResult(new List<ProductCombo>())
            : _dbContext.ProductCombos.Where(x => comboGoodsIds.Contains(x.ComboGoodsId)).ToListAsync(ct);

    public Task<List<Product>> FindProductsByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => ids.Count == 0
            ? Task.FromResult(new List<Product>())
            : _dbContext.Products.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);

    // R3.6 会员资产与复杂权益
    public Task<RechargeOrder?> FindRechargeOrderByNoAsync(string orderNo, CancellationToken ct = default)
        => _dbContext.RechargeOrders.FirstOrDefaultAsync(x => x.OrderNo == orderNo, ct);

    public async Task AddRechargeOrderAsync(RechargeOrder order, CancellationToken ct = default)
        => await _dbContext.RechargeOrders.AddAsync(order, ct);

    public Task<List<MemberCoupon>> ListMemberCouponsBySourceOrderNoAsync(string sourceOrderNo, CancellationToken ct = default)
        => _dbContext.MemberCoupons.Where(x => x.SourceOrderNo == sourceOrderNo).OrderBy(x => x.Id).ToListAsync(ct);

    public Task<List<MemberCoupon>> ListUnusedMemberCouponsByRuleAsync(long memberId, long ruleId, int take, CancellationToken ct = default)
        => _dbContext.MemberCoupons
            .Where(x => x.MemberId == memberId && x.RuleId == ruleId && x.Status == "UNUSED")
            .OrderByDescending(x => x.GetTime).ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(ct);

    public Task<List<CouponRule>> ListCouponRulesAsync(CancellationToken ct = default)
        => _dbContext.CouponRules.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<CouponRule?> FindCouponRuleByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.CouponRules.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddCouponRuleAsync(CouponRule rule, CancellationToken ct = default)
        => await _dbContext.CouponRules.AddAsync(rule, ct);

    public Task RemoveCouponRuleAsync(CouponRule rule, CancellationToken ct = default)
    {
        _dbContext.CouponRules.Remove(rule);
        return Task.CompletedTask;
    }

    public Task<int> CountMemberCouponsByRuleAsync(long ruleId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.CountAsync(x => x.RuleId == ruleId, ct);

    public Task<List<MemberCoupon>> ListUnusedMemberCouponsByMemberAsync(long memberId, CancellationToken ct = default)
        => _dbContext.MemberCoupons.AsNoTracking()
            .Where(x => x.MemberId == memberId && x.Status == "UNUSED")
            .OrderBy(x => x.GetTime).ThenBy(x => x.Id)
            .ToListAsync(ct);

    public Task<List<BrandBenefitTier>> ListBrandBenefitTiersAsync(CancellationToken ct = default)
        => _dbContext.BrandBenefitTiers.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<BrandBenefitTier?> FindBrandBenefitTierByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.BrandBenefitTiers.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default)
        => await _dbContext.BrandBenefitTiers.AddAsync(tier, ct);

    public Task RemoveBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default)
    {
        _dbContext.BrandBenefitTiers.Remove(tier);
        return Task.CompletedTask;
    }

    public Task<List<BrandAmountPackage>> ListBrandAmountPackagesAsync(CancellationToken ct = default)
        => _dbContext.BrandAmountPackages.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<BrandAmountPackage?> FindBrandAmountPackageByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.BrandAmountPackages.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default)
        => await _dbContext.BrandAmountPackages.AddAsync(pkg, ct);

    public Task RemoveBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default)
    {
        _dbContext.BrandAmountPackages.Remove(pkg);
        return Task.CompletedTask;
    }

    public Task<MemberQuantityRight?> FindMemberQuantityRightByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberQuantityRight?> FindMemberQuantityRightByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberQuantityRights.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public async Task AddMemberQuantityRightAsync(MemberQuantityRight right, CancellationToken ct = default)
        => await _dbContext.MemberQuantityRights.AddAsync(right, ct);

    public async Task AddMemberQuantityRightLogAsync(MemberQuantityRightLog log, CancellationToken ct = default)
        => await _dbContext.MemberQuantityRightLogs.AddAsync(log, ct);

    public Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsAsync(long rightId, CancellationToken ct = default)
        => _dbContext.MemberQuantityRightLogs.AsNoTracking().Where(x => x.RightId == rightId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberQuantityRightLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<MemberQuantityPickup?> FindMemberQuantityPickupByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberQuantityPickups.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberQuantityPickup?> FindMemberQuantityPickupByNoAsync(string pickupNo, CancellationToken ct = default)
        => _dbContext.MemberQuantityPickups.AsNoTracking().FirstOrDefaultAsync(x => x.PickupNo == pickupNo, ct);

    public Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default)
    {
        var prefix = pickupNo + "-";
        return _dbContext.MemberQuantityPickups.AsNoTracking()
            .Where(x => x.PickupNo == pickupNo || x.PickupNo.StartsWith(prefix))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => rightId.HasValue
            ? _dbContext.MemberQuantityPickups.AsNoTracking().Where(x => x.RightId == rightId.Value).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct)
            : _dbContext.MemberQuantityPickups.AsNoTracking().OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public async Task AddMemberQuantityPickupAsync(MemberQuantityPickup pickup, CancellationToken ct = default)
        => await _dbContext.MemberQuantityPickups.AddAsync(pickup, ct);

    public Task<MemberAmountRight?> FindMemberAmountRightByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberAmountRights.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberAmountRight?> FindMemberAmountRightByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberAmountRights.FirstOrDefaultAsync(x => x.RequestNo == requestNo, ct);

    public async Task AddMemberAmountRightAsync(MemberAmountRight right, CancellationToken ct = default)
        => await _dbContext.MemberAmountRights.AddAsync(right, ct);

    public async Task AddMemberAmountRightLogAsync(MemberAmountRightLog log, CancellationToken ct = default)
        => await _dbContext.MemberAmountRightLogs.AddAsync(log, ct);

    public Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsAsync(long rightId, CancellationToken ct = default)
        => _dbContext.MemberAmountRightLogs.AsNoTracking().Where(x => x.RightId == rightId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberAmountRightLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<MemberAmountPickup?> FindMemberAmountPickupByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberAmountPickups.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<MemberAmountPickup?> FindMemberAmountPickupByNoAsync(string pickupNo, CancellationToken ct = default)
        => _dbContext.MemberAmountPickups.AsNoTracking().FirstOrDefaultAsync(x => x.PickupNo == pickupNo, ct);

    public Task<List<MemberAmountPickup>> ListMemberAmountPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default)
    {
        var prefix = pickupNo + "-";
        return _dbContext.MemberAmountPickups.AsNoTracking()
            .Where(x => x.PickupNo == pickupNo || x.PickupNo.StartsWith(prefix))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<List<MemberAmountPickup>> ListMemberAmountPickupsAsync(long? rightId = null, CancellationToken ct = default)
        => rightId.HasValue
            ? _dbContext.MemberAmountPickups.AsNoTracking().Where(x => x.RightId == rightId.Value).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct)
            : _dbContext.MemberAmountPickups.AsNoTracking().OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public async Task AddMemberAmountPickupAsync(MemberAmountPickup pickup, CancellationToken ct = default)
        => await _dbContext.MemberAmountPickups.AddAsync(pickup, ct);

    public Task<MemberTargetPlan?> FindMemberTargetPlanByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.MemberTargetPlans.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<List<MemberTargetPlan>> ListActiveMemberTargetPlansByMemberAndBrandsAsync(long memberId, IReadOnlyCollection<long> brandIds, CancellationToken ct = default)
        => brandIds.Count == 0
            ? Task.FromResult(new List<MemberTargetPlan>())
            : _dbContext.MemberTargetPlans
                .Where(x => x.MemberId == memberId && x.Status == MemberTargetPlan.StatusActive && brandIds.Contains(x.BrandId))
                .OrderBy(x => x.Id)
                .ToListAsync(ct);

    public async Task AddMemberTargetPlanAsync(MemberTargetPlan plan, CancellationToken ct = default)
        => await _dbContext.MemberTargetPlans.AddAsync(plan, ct);

    public async Task AddMemberTargetProgressLogAsync(MemberTargetProgressLog log, CancellationToken ct = default)
        => await _dbContext.MemberTargetProgressLogs.AddAsync(log, ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsAsync(long planId, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.PlanId == planId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).ToListAsync(ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);

    public Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByRefOrderNoAsync(string refOrderNo, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().Where(x => x.RefOrderNo == refOrderNo).OrderBy(x => x.Id).ToListAsync(ct);

    public Task<bool> ExistsMemberTargetProgressLogByRequestNoAsync(string requestNo, CancellationToken ct = default)
        => _dbContext.MemberTargetProgressLogs.AsNoTracking().AnyAsync(x => x.RequestNo == requestNo, ct);

    // R3.9 真实字典表与树形资源权限表
    public Task<List<SysDict>> ListSysDictsAsync(CancellationToken ct = default)
        => _dbContext.SysDicts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<SysDict?> FindSysDictByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysDicts.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<SysDict?> FindSysDictByNameAsync(string dictName, CancellationToken ct = default)
        => _dbContext.SysDicts.FirstOrDefaultAsync(x => x.DictName == dictName, ct);

    public async Task AddSysDictAsync(SysDict dict, CancellationToken ct = default)
        => await _dbContext.SysDicts.AddAsync(dict, ct);

    public Task RemoveSysDictAsync(SysDict dict, CancellationToken ct = default)
    {
        _dbContext.SysDicts.Remove(dict);
        return Task.CompletedTask;
    }

    public Task<List<SysDictDetail>> ListSysDictDetailsAsync(string? dictName = null, CancellationToken ct = default)
    {
        var q = _dbContext.SysDictDetails.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(dictName))
        {
            q = q.Where(x => x.Dict == dictName);
        }
        return q.OrderBy(x => x.Sort).ThenBy(x => x.Id).ToListAsync(ct);
    }

    public Task<SysDictDetail?> FindSysDictDetailByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysDictDetails.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default)
        => await _dbContext.SysDictDetails.AddAsync(detail, ct);

    public Task RemoveSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default)
    {
        _dbContext.SysDictDetails.Remove(detail);
        return Task.CompletedTask;
    }

    public async Task RemoveSysDictDetailsByDictAsync(string dictName, CancellationToken ct = default)
    {
        var items = await _dbContext.SysDictDetails.Where(x => x.Dict == dictName).ToListAsync(ct);
        if (items.Count > 0)
        {
            _dbContext.SysDictDetails.RemoveRange(items);
        }
    }

    public Task<List<SysPermission>> ListSysPermissionsAsync(CancellationToken ct = default)
        => _dbContext.SysPermissions.AsNoTracking().OrderBy(x => x.Sort).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<SysPermission?> FindSysPermissionByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysPermissions.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddSysPermissionAsync(SysPermission permission, CancellationToken ct = default)
        => await _dbContext.SysPermissions.AddAsync(permission, ct);

    public Task RemoveSysPermissionsAsync(IReadOnlyCollection<SysPermission> permissions, CancellationToken ct = default)
    {
        if (permissions.Count > 0)
        {
            _dbContext.SysPermissions.RemoveRange(permissions);
        }
        return Task.CompletedTask;
    }

    public Task<CloudMemberSyncConfig?> FindCloudSyncConfigAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncConfigs.FirstOrDefaultAsync(x => x.Id == CloudMemberSyncConfig.SingletonId, ct);

    public async Task AddCloudSyncConfigAsync(CloudMemberSyncConfig config, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncConfigs.AddAsync(config, ct);

    public Task<CloudMemberSyncBootstrap?> FindCloudSyncBootstrapAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncBootstraps.FirstOrDefaultAsync(x => x.Id == CloudMemberSyncBootstrap.SingletonId, ct);

    public async Task AddCloudSyncBootstrapAsync(CloudMemberSyncBootstrap bootstrap, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncBootstraps.AddAsync(bootstrap, ct);

    public Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByMemberIdAsync(long memberId, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.MemberId == memberId, ct);

    public Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddCloudSyncOutboxAsync(CloudMemberSyncOutbox outbox, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncOutboxes.AddAsync(outbox, ct);

    public Task<List<CloudMemberSyncOutbox>> ListDueCloudSyncOutboxesAsync(DateTime utcNow, int limit, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes
            .Where(x => (x.Status == CloudMemberSyncOutbox.StatusPending || x.Status == CloudMemberSyncOutbox.StatusFailed)
                        && x.NextRetryAt <= utcNow)
            .OrderBy(x => x.Id)
            .Take(limit)
            .ToListAsync(ct);

    public Task<List<CloudMemberSyncOutbox>> ListExpiredProcessingCloudSyncOutboxesAsync(DateTime expiredBeforeUtc, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes
            .Where(x => x.Status == CloudMemberSyncOutbox.StatusProcessing
                        && (x.ProcessingAt == null || x.ProcessingAt < expiredBeforeUtc))
            .ToListAsync(ct);

    public Task<List<CloudMemberSyncOutbox>> ListRecentCloudSyncOutboxesAsync(string? statusFilter, int limit, CancellationToken ct = default)
    {
        var query = _dbContext.CloudMemberSyncOutboxes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var normalized = statusFilter.Trim().ToUpperInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        return query
            .OrderByDescending(x => x.UpdateTime)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);
    }

    public async Task<(List<CloudMemberSyncOutbox> Items, int TotalCount)> QueryCloudSyncOutboxesPageAsync(
        string? statusFilter,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var query = _dbContext.CloudMemberSyncOutboxes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var normalized = statusFilter.Trim().ToUpperInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            var matchedMemberIds = await _dbContext.Members.AsNoTracking()
                .Where(m => m.Name.Contains(kw) || m.Phone.Contains(kw) || m.Code.Contains(kw))
                .Select(m => m.Id)
                .ToListAsync(ct);

            var hasLong = long.TryParse(kw, out var parsedMemberId);
            query = query.Where(x =>
                matchedMemberIds.Contains(x.MemberId)
                || (hasLong && x.MemberId == parsedMemberId)
                || (x.LastError != null && x.LastError.Contains(kw)));
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(x => x.UpdateTime)
            .ThenByDescending(x => x.Id)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<long> CountCloudSyncOutboxByStatusAsync(string status, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.AsNoTracking().LongCountAsync(x => x.Status == status, ct);

    public Task<DateTime?> FindLastCloudSyncSentAtAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.AsNoTracking()
            .Where(x => x.SentAt != null)
            .OrderByDescending(x => x.SentAt)
            .Select(x => x.SentAt)
            .FirstOrDefaultAsync(ct);

    public Task<List<MemberProfile>> ListMembersForCloudSyncChunkAsync(long cursorMemberId, bool includeDeleted, int limit, CancellationToken ct = default)
    {
        var query = _dbContext.Members.AsNoTracking().Where(x => x.Id > cursorMemberId);
        if (!includeDeleted)
        {
            query = query.Where(x => !x.Deleted);
        }

        return query.OrderBy(x => x.Id).Take(limit).ToListAsync(ct);
    }

    public async Task MarkCloudSyncOutboxAsync(long memberId, string operation, DateTime utcNow, CancellationToken ct = default)
    {
        if (memberId <= 0)
        {
            return;
        }

        // First check local tracked entities so multiple marks in the same transaction coalesce cleanly.
        var local = _dbContext.CloudMemberSyncOutboxes.Local.FirstOrDefault(x => x.MemberId == memberId);
        var existing = local ?? await _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.MemberId == memberId, ct);
        if (existing is null)
        {
            await _dbContext.CloudMemberSyncOutboxes.AddAsync(CloudMemberSyncOutbox.Create(memberId, operation, utcNow), ct);
        }
        else
        {
            existing.MarkLatest(operation, utcNow);
        }
    }

    // ==================== FM-06 轻量化经营收支管理 ====================

    public Task<List<OperatingCategory>> ListOperatingCategoriesAsync(CancellationToken ct = default)
        => _dbContext.OperatingCategories.AsNoTracking()
            .OrderBy(x => x.Direction)
            .ThenBy(x => x.Sort)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

    public Task<OperatingCategory?> FindOperatingCategoryByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.OperatingCategories.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default)
        => await _dbContext.OperatingCategories.AddAsync(category, ct);

    public Task RemoveOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default)
    {
        _dbContext.OperatingCategories.Remove(category);
        return Task.CompletedTask;
    }

    public Task<List<OperatingEntry>> ListOperatingEntriesAsync(
        DateTime? startDate = null,
        DateTime? endDate = null,
        string? direction = null,
        long? categoryId = null,
        CancellationToken ct = default)
    {
        var query = _dbContext.OperatingEntries.AsNoTracking().AsQueryable();
        if (startDate.HasValue)
        {
            var s = startDate.Value.Date;
            query = query.Where(x => x.BusinessDate >= s);
        }
        if (endDate.HasValue)
        {
            var e = endDate.Value.Date;
            query = query.Where(x => x.BusinessDate <= e);
        }
        if (!string.IsNullOrWhiteSpace(direction))
        {
            var d = direction.Trim().ToUpperInvariant();
            query = query.Where(x => x.Direction == d);
        }
        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(x => x.CategoryId == categoryId.Value);
        }
        return query.OrderByDescending(x => x.BusinessDate).ThenByDescending(x => x.Id).ToListAsync(ct);
    }

    public Task<OperatingEntry?> FindOperatingEntryByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.OperatingEntries.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default)
        => await _dbContext.OperatingEntries.AddAsync(entry, ct);

    public Task RemoveOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default)
    {
        _dbContext.OperatingEntries.Remove(entry);
        return Task.CompletedTask;
    }

    public Task<CloudBackupConfig?> FindCloudBackupConfigAsync(CancellationToken ct = default)
        => _dbContext.CloudBackupConfigs.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    public async Task AddCloudBackupConfigAsync(CloudBackupConfig config, CancellationToken ct = default)
        => await _dbContext.CloudBackupConfigs.AddAsync(config, ct);

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }

        await _dbContext.DisposeAsync();
    }
}
