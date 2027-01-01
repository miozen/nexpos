using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Application.Abstractions;

/// <summary>
/// 短生命周期持久化会话契约：解耦 Application 与 Infrastructure 中的 WanxiangDbContext。
/// </summary>
public interface IPersistenceSession : IAsyncDisposable
{
    Task BeginTransactionAsync(CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    Task<StoreProfile?> GetPrimaryStoreProfileAsync(CancellationToken ct = default);
    Task AddStoreProfileAsync(StoreProfile profile, CancellationToken ct = default);
    Task<int> AdjustCashFloatAtomicallyAsync(long storeId, decimal delta, CancellationToken ct = default);

    Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken ct = default);
    Task<AppUser?> FindUserByIdAsync(long userId, CancellationToken ct = default);
    Task<List<AppUser>> ListUsersAsync(CancellationToken ct = default);
    Task AddUserAsync(AppUser user, CancellationToken ct = default);
    Task RemoveUserAsync(AppUser user, CancellationToken ct = default);

    Task<Role?> FindRoleByIdAsync(long roleId, CancellationToken ct = default);
    Task<Role?> FindRoleByCodeAsync(string roleCode, CancellationToken ct = default);
    Task<List<Role>> ListRolesAsync(CancellationToken ct = default);
    Task AddRoleAsync(Role role, CancellationToken ct = default);
    Task RemoveRoleAsync(Role role, CancellationToken ct = default);

    Task<List<UserRole>> ListUserRolesAsync(CancellationToken ct = default);
    Task<List<UserRole>> ListUserRolesByUserAsync(long userId, CancellationToken ct = default);
    Task<List<UserRole>> ListUserRolesByRoleAsync(long roleId, CancellationToken ct = default);
    Task AddUserRoleAsync(UserRole userRole, CancellationToken ct = default);
    Task RemoveUserRoleAsync(UserRole userRole, CancellationToken ct = default);

    Task<List<RolePermission>> ListRolePermissionsAsync(CancellationToken ct = default);
    Task<List<RolePermission>> ListRolePermissionsByRoleAsync(long roleId, CancellationToken ct = default);
    Task AddRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default);
    Task RemoveRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default);

    Task<PrintConfig?> GetPrintConfigAsync(CancellationToken ct = default);
    Task AddPrintConfigAsync(PrintConfig config, CancellationToken ct = default);
    Task<BusinessStrategy?> GetBusinessStrategyAsync(CancellationToken ct = default);
    Task AddBusinessStrategyAsync(BusinessStrategy strategy, CancellationToken ct = default);
    Task<CustomerDisplayConfig?> GetCustomerDisplayConfigAsync(CancellationToken ct = default);
    Task AddCustomerDisplayConfigAsync(CustomerDisplayConfig config, CancellationToken ct = default);
    Task<List<BrandConfig>> ListBrandConfigsAsync(CancellationToken ct = default);
    Task<BrandConfig?> FindBrandConfigByCodeAsync(string brandCode, CancellationToken ct = default);
    Task AddBrandConfigAsync(BrandConfig config, CancellationToken ct = default);
    Task RemoveBrandConfigAsync(BrandConfig config, CancellationToken ct = default);

    // P2.2 商品资料域
    Task<List<ProductBrand>> ListProductBrandsAsync(CancellationToken ct = default);
    Task<ProductBrand?> FindProductBrandByIdAsync(long id, CancellationToken ct = default);
    Task<ProductBrand?> FindProductBrandByNameAsync(string name, CancellationToken ct = default);
    Task AddProductBrandAsync(ProductBrand brand, CancellationToken ct = default);
    Task RemoveProductBrandAsync(ProductBrand brand, CancellationToken ct = default);

    Task<List<ProductCategory>> ListProductCategoriesAsync(CancellationToken ct = default);
    Task<ProductCategory?> FindProductCategoryByIdAsync(long id, CancellationToken ct = default);
    Task AddProductCategoryAsync(ProductCategory category, CancellationToken ct = default);
    Task RemoveProductCategoryAsync(ProductCategory category, CancellationToken ct = default);

    Task<List<Product>> ListProductsAsync(CancellationToken ct = default);
    Task<Product?> FindProductByIdAsync(long id, CancellationToken ct = default);
    Task<Product?> FindProductByBarcodeAsync(string barcode, CancellationToken ct = default);
    Task AddProductAsync(Product product, CancellationToken ct = default);
    Task RemoveProductAsync(Product product, CancellationToken ct = default);

    Task<List<ProductCombo>> ListProductCombosAsync(CancellationToken ct = default);
    Task<List<ProductCombo>> ListCombosByGoodsIdAsync(long comboGoodsId, CancellationToken ct = default);
    Task AddProductComboAsync(ProductCombo combo, CancellationToken ct = default);
    Task RemoveProductComboAsync(ProductCombo combo, CancellationToken ct = default);

    Task<List<SkuLevelPrice>> ListSkuLevelPricesAsync(CancellationToken ct = default);
    Task<List<SkuLevelPrice>> ListLevelPricesBySkuAsync(long skuId, CancellationToken ct = default);
    Task<SkuLevelPrice?> FindLevelPriceAsync(long skuId, string levelCode, CancellationToken ct = default);
    Task AddLevelPriceAsync(SkuLevelPrice price, CancellationToken ct = default);
    Task RemoveLevelPriceAsync(SkuLevelPrice price, CancellationToken ct = default);

    Task<List<MemberLevel>> ListMemberLevelsAsync(CancellationToken ct = default);
    Task<MemberLevel?> FindMemberLevelByCodeAsync(string levelCode, CancellationToken ct = default);
    Task<MemberLevel?> FindMemberLevelByIdAsync(long id, CancellationToken ct = default);
    Task AddMemberLevelAsync(MemberLevel level, CancellationToken ct = default);
    Task RemoveMemberLevelAsync(MemberLevel level, CancellationToken ct = default);

    // P2.4 会员档案
    Task<List<MemberProfile>> ListMembersAsync(CancellationToken ct = default);
    Task<List<MemberProfile>> FindMembersByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);
    Task<MemberProfile?> FindMemberByIdAsync(long id, CancellationToken ct = default);
    Task<MemberProfile?> FindMemberByCodeAsync(string code, CancellationToken ct = default);
    Task<MemberProfile?> FindMemberByPhoneAsync(string phone, CancellationToken ct = default);
    Task AddMemberAsync(MemberProfile member, CancellationToken ct = default);

    Task<List<MemberBrandLevel>> ListMemberBrandLevelsAsync(CancellationToken ct = default);
    Task<List<MemberBrandLevel>> ListMemberBrandLevelsByMemberAsync(long memberId, CancellationToken ct = default);
    Task AddMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default);
    Task UpdateMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default);
    Task RemoveMemberBrandLevelAsync(MemberBrandLevel level, CancellationToken ct = default);

    Task<List<MemberLog>> ListMemberLogsAsync(CancellationToken ct = default);
    Task AddMemberLogAsync(MemberLog log, CancellationToken ct = default);

    Task<List<MemberMerge>> ListMemberMergesAsync(CancellationToken ct = default);
    Task<MemberMerge?> FindMemberMergeByNoAsync(string mergeNo, CancellationToken ct = default);
    Task<MemberMerge?> FindMemberMergeBySourceAsync(long sourceMemberId, CancellationToken ct = default);
    Task AddMemberMergeAsync(MemberMerge merge, CancellationToken ct = default);

    Task<List<MemberCoupon>> ListMemberCouponsAsync(CancellationToken ct = default);
    Task AddMemberCouponAsync(MemberCoupon coupon, CancellationToken ct = default);
    Task<int> TransferUnusedMemberCouponsAsync(long sourceMemberId, long targetMemberId, CancellationToken ct = default);
    Task<List<RechargeOrder>> ListRechargeOrdersAsync(CancellationToken ct = default);
    Task<List<MemberQuantityRight>> ListMemberQuantityRightsAsync(CancellationToken ct = default);
    Task<List<MemberAmountRight>> ListMemberAmountRightsAsync(CancellationToken ct = default);
    Task<List<MemberTargetPlan>> ListMemberTargetPlansAsync(CancellationToken ct = default);
    Task<List<SalesOrder>> ListSalesOrdersAsync(CancellationToken ct = default);
    Task<List<SalesOrderItem>> ListSalesOrderItemsAsync(CancellationToken ct = default);

    // P2.3 库存 / 盘点 / 流水
    Task<List<InventoryDoc>> ListInventoryDocsAsync(CancellationToken ct = default);
    Task AddInventoryDocAsync(InventoryDoc doc, CancellationToken ct = default);
    Task<List<InventoryDocItem>> ListInventoryDocItemsAsync(CancellationToken ct = default);
    Task AddInventoryDocItemAsync(InventoryDocItem item, CancellationToken ct = default);
    Task<List<StockLog>> ListStockLogsAsync(CancellationToken ct = default);
    Task AddStockLogAsync(StockLog log, CancellationToken ct = default);
    Task<List<TurnoverWarningSnapshot>> ListTurnoverWarningSnapshotsAsync(CancellationToken ct = default);
    Task AddTurnoverWarningSnapshotAsync(TurnoverWarningSnapshot snapshot, CancellationToken ct = default);
    /// <summary>原子扣减库存，返回受影响行数（旧版 CAS：WHERE stock &gt;= qty）。</summary>
    Task<int> DeductStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default);
    /// <summary>原子加回库存（退货/会员退回），返回受影响行数。</summary>
    Task<int> AddStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default);
    /// <summary>DEF-032：原子增减商品累计销量（最小为 0）。</summary>
    Task<int> AdjustProductSalesAtomicallyAsync(long goodsId, long delta, CancellationToken ct = default);
    Task<TurnoverWarningSnapshot?> FindTurnoverWarningSnapshotByDateAsync(DateTime snapshotDate, CancellationToken ct = default);

    // P3 普通收银交易闭环
    Task<SalesOrder?> FindSalesOrderByNoAsync(string orderNo, CancellationToken ct = default);
    Task<SalesOrder?> FindSalesOrderByRequestNoAsync(string requestNo, CancellationToken ct = default);
    Task<List<SalesOrderItem>> ListSalesOrderItemsByNoAsync(string orderNo, CancellationToken ct = default);
    Task AddSalesOrderAsync(SalesOrder order, CancellationToken ct = default);
    Task AddSalesOrderItemAsync(SalesOrderItem item, CancellationToken ct = default);
    Task AddSalesOrderPayAsync(SalesOrderPay pay, CancellationToken ct = default);
    Task<List<SalesOrderPay>> ListSalesOrderPaysByNoAsync(string orderNo, CancellationToken ct = default);
    Task<List<SalesOrderPay>> ListSalesOrderPaysAsync(CancellationToken ct = default);
    Task AddOrderLogAsync(OrderLog log, CancellationToken ct = default);
    Task<List<OrderLog>> ListOrderLogsByOrderIdAsync(long orderId, CancellationToken ct = default);

    /// <summary>原子递增日序列并返回新值（旧版 FOR UPDATE + 自增）。</summary>
    Task<int> NextDocumentSequenceAsync(string prefix, string businessDate, DateTime utcNow, CancellationToken ct = default);
    /// <summary>插入退款幂等键；重复返回 false（主键冲突）。</summary>
    Task<bool> TryInsertRefundIdempotentAsync(RefundIdempotent idem, CancellationToken ct = default);
    Task AddMemberTransactionAsync(MemberTransaction transaction, CancellationToken ct = default);

    /// <summary>原子调整会员余额，返回受影响行数（CAS：balance + delta &gt;= 0）。</summary>
    Task<int> AdjustMemberBalanceAtomicallyAsync(long memberId, decimal delta, CancellationToken ct = default);
    /// <summary>读取会员当前余额。</summary>
    Task<decimal> GetMemberBalanceAsync(long memberId, CancellationToken ct = default);
    /// <summary>原子扣减会员消费统计与单品会员券额（对应旧版 UmsMemberMapper.consumeAsset）。</summary>
    Task<int> ConsumeMemberAssetAtomicallyAsync(long memberId, decimal consumeAmount, decimal couponDeduct, DateTime utcNow, CancellationToken ct = default);
    /// <summary>原子回补会员消费统计、单品会员券额与取消次数（对应旧版 UmsMemberMapper.processReturnAsset）。</summary>
    Task<int> RestoreMemberAssetAtomicallyAsync(long memberId, decimal refundSales, decimal refundCoupon, bool increaseCancelTimes, DateTime utcNow, CancellationToken ct = default);
    /// <summary>把某订单未使用的满减券数量（ruleId=1）原子核销指定张数并记录 orderNo/useTime，返回受影响行数。</summary>
    Task<int> ConsumeMemberCouponsAsync(long memberId, string orderNo, int count, DateTime utcNow, long? ruleId = null, int validDays = 0, CancellationToken ct = default);
    /// <summary>整单退款按 orderNo 精确还原已核销满减券为 UNUSED（清空 orderNo/useTime），返回还原张数。</summary>
    Task<int> RestoreMemberCouponsForOrderAsync(long memberId, string orderNo, CancellationToken ct = default);
    /// <summary>统计会员当前未使用满减券数量（用于 MemberLog.AfterAmount）。</summary>
    Task<int> CountUnusedMemberCouponsAsync(long memberId, CancellationToken ct = default);
    /// <summary>批量查询套餐子品关系。</summary>
    Task<List<ProductCombo>> ListCombosByGoodsIdsAsync(IReadOnlyCollection<long> comboGoodsIds, CancellationToken ct = default);
    /// <summary>批量按主键查询商品快照（用于扣/回库后读取最新库存）。</summary>
    Task<List<Product>> FindProductsByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);

    // R3.6 会员资产与复杂权益
    Task<RechargeOrder?> FindRechargeOrderByNoAsync(string orderNo, CancellationToken ct = default);
    Task AddRechargeOrderAsync(RechargeOrder order, CancellationToken ct = default);
    Task<List<MemberCoupon>> ListMemberCouponsBySourceOrderNoAsync(string sourceOrderNo, CancellationToken ct = default);
    Task<List<MemberCoupon>> ListUnusedMemberCouponsByRuleAsync(long memberId, long ruleId, int take, CancellationToken ct = default);

    Task<List<CouponRule>> ListCouponRulesAsync(CancellationToken ct = default);
    Task<CouponRule?> FindCouponRuleByIdAsync(long id, CancellationToken ct = default);
    Task AddCouponRuleAsync(CouponRule rule, CancellationToken ct = default);
    Task RemoveCouponRuleAsync(CouponRule rule, CancellationToken ct = default);
    Task<int> CountMemberCouponsByRuleAsync(long ruleId, CancellationToken ct = default);
    Task<List<MemberCoupon>> ListUnusedMemberCouponsByMemberAsync(long memberId, CancellationToken ct = default);

    Task<List<BrandBenefitTier>> ListBrandBenefitTiersAsync(CancellationToken ct = default);
    Task<BrandBenefitTier?> FindBrandBenefitTierByIdAsync(long id, CancellationToken ct = default);
    Task AddBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default);
    Task RemoveBrandBenefitTierAsync(BrandBenefitTier tier, CancellationToken ct = default);

    Task<List<BrandAmountPackage>> ListBrandAmountPackagesAsync(CancellationToken ct = default);
    Task<BrandAmountPackage?> FindBrandAmountPackageByIdAsync(long id, CancellationToken ct = default);
    Task AddBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default);
    Task RemoveBrandAmountPackageAsync(BrandAmountPackage pkg, CancellationToken ct = default);

    Task<MemberQuantityRight?> FindMemberQuantityRightByIdAsync(long id, CancellationToken ct = default);
    Task<MemberQuantityRight?> FindMemberQuantityRightByRequestNoAsync(string requestNo, CancellationToken ct = default);
    Task AddMemberQuantityRightAsync(MemberQuantityRight right, CancellationToken ct = default);
    Task AddMemberQuantityRightLogAsync(MemberQuantityRightLog log, CancellationToken ct = default);
    Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsAsync(long rightId, CancellationToken ct = default);
    Task<List<MemberQuantityRightLog>> ListMemberQuantityRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default);
    Task<MemberQuantityPickup?> FindMemberQuantityPickupByIdAsync(long id, CancellationToken ct = default);
    Task<MemberQuantityPickup?> FindMemberQuantityPickupByNoAsync(string pickupNo, CancellationToken ct = default);
    Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default);
    Task<List<MemberQuantityPickup>> ListMemberQuantityPickupsAsync(long? rightId = null, CancellationToken ct = default);
    Task AddMemberQuantityPickupAsync(MemberQuantityPickup pickup, CancellationToken ct = default);

    Task<MemberAmountRight?> FindMemberAmountRightByIdAsync(long id, CancellationToken ct = default);
    Task<MemberAmountRight?> FindMemberAmountRightByRequestNoAsync(string requestNo, CancellationToken ct = default);
    Task AddMemberAmountRightAsync(MemberAmountRight right, CancellationToken ct = default);
    Task AddMemberAmountRightLogAsync(MemberAmountRightLog log, CancellationToken ct = default);
    Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsAsync(long rightId, CancellationToken ct = default);
    Task<List<MemberAmountRightLog>> ListMemberAmountRightLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default);
    Task<MemberAmountPickup?> FindMemberAmountPickupByIdAsync(long id, CancellationToken ct = default);
    Task<MemberAmountPickup?> FindMemberAmountPickupByNoAsync(string pickupNo, CancellationToken ct = default);
    Task<List<MemberAmountPickup>> ListMemberAmountPickupsByBatchNoAsync(string pickupNo, CancellationToken ct = default);
    Task<List<MemberAmountPickup>> ListMemberAmountPickupsAsync(long? rightId = null, CancellationToken ct = default);
    Task AddMemberAmountPickupAsync(MemberAmountPickup pickup, CancellationToken ct = default);

    Task<MemberTargetPlan?> FindMemberTargetPlanByIdAsync(long id, CancellationToken ct = default);
    Task<List<MemberTargetPlan>> ListActiveMemberTargetPlansByMemberAndBrandsAsync(long memberId, IReadOnlyCollection<long> brandIds, CancellationToken ct = default);
    Task AddMemberTargetPlanAsync(MemberTargetPlan plan, CancellationToken ct = default);
    Task AddMemberTargetProgressLogAsync(MemberTargetProgressLog log, CancellationToken ct = default);
    Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsAsync(long planId, CancellationToken ct = default);
    Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByMemberAsync(long memberId, int limit, CancellationToken ct = default);
    Task<List<MemberTargetProgressLog>> ListMemberTargetProgressLogsByRefOrderNoAsync(string refOrderNo, CancellationToken ct = default);
    Task<bool> ExistsMemberTargetProgressLogByRequestNoAsync(string requestNo, CancellationToken ct = default);

    // R3.9 真实字典表与树形资源权限表（1:1 对齐旧版 sys_dict / sys_dict_detail / sys_permission）
    Task<List<SysDict>> ListSysDictsAsync(CancellationToken ct = default);
    Task<SysDict?> FindSysDictByIdAsync(long id, CancellationToken ct = default);
    Task<SysDict?> FindSysDictByNameAsync(string dictName, CancellationToken ct = default);
    Task AddSysDictAsync(SysDict dict, CancellationToken ct = default);
    Task RemoveSysDictAsync(SysDict dict, CancellationToken ct = default);

    Task<List<SysDictDetail>> ListSysDictDetailsAsync(string? dictName = null, CancellationToken ct = default);
    Task<SysDictDetail?> FindSysDictDetailByIdAsync(long id, CancellationToken ct = default);
    Task AddSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default);
    Task RemoveSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default);
    Task RemoveSysDictDetailsByDictAsync(string dictName, CancellationToken ct = default);

    Task<List<SysPermission>> ListSysPermissionsAsync(CancellationToken ct = default);
    Task<SysPermission?> FindSysPermissionByIdAsync(long id, CancellationToken ct = default);
    Task AddSysPermissionAsync(SysPermission permission, CancellationToken ct = default);
    Task RemoveSysPermissionsAsync(IReadOnlyCollection<SysPermission> permissions, CancellationToken ct = default);

    // R3.10 NexPos云同步
    Task<CloudMemberSyncConfig?> FindCloudSyncConfigAsync(CancellationToken ct = default);
    Task AddCloudSyncConfigAsync(CloudMemberSyncConfig config, CancellationToken ct = default);
    Task<CloudMemberSyncBootstrap?> FindCloudSyncBootstrapAsync(CancellationToken ct = default);
    Task AddCloudSyncBootstrapAsync(CloudMemberSyncBootstrap bootstrap, CancellationToken ct = default);
    Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByMemberIdAsync(long memberId, CancellationToken ct = default);
    Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByIdAsync(long id, CancellationToken ct = default);
    Task AddCloudSyncOutboxAsync(CloudMemberSyncOutbox outbox, CancellationToken ct = default);
    Task<List<CloudMemberSyncOutbox>> ListDueCloudSyncOutboxesAsync(DateTime utcNow, int limit, CancellationToken ct = default);
    Task<List<CloudMemberSyncOutbox>> ListExpiredProcessingCloudSyncOutboxesAsync(DateTime expiredBeforeUtc, CancellationToken ct = default);
    Task<List<CloudMemberSyncOutbox>> ListRecentCloudSyncOutboxesAsync(string? statusFilter, int limit, CancellationToken ct = default);
    Task<(List<CloudMemberSyncOutbox> Items, int TotalCount)> QueryCloudSyncOutboxesPageAsync(string? statusFilter, string? keyword, int page, int pageSize, CancellationToken ct = default);
    Task<long> CountCloudSyncOutboxByStatusAsync(string status, CancellationToken ct = default);
    Task<DateTime?> FindLastCloudSyncSentAtAsync(CancellationToken ct = default);
    Task<List<MemberProfile>> ListMembersForCloudSyncChunkAsync(long cursorMemberId, bool includeDeleted, int limit, CancellationToken ct = default);
    Task MarkCloudSyncOutboxAsync(long memberId, string operation, DateTime utcNow, CancellationToken ct = default);

    // FM-06 轻量化经营收支管理
    Task<List<OperatingCategory>> ListOperatingCategoriesAsync(CancellationToken ct = default);
    Task<OperatingCategory?> FindOperatingCategoryByIdAsync(long id, CancellationToken ct = default);
    Task AddOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default);
    Task RemoveOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default);
    Task<List<OperatingEntry>> ListOperatingEntriesAsync(DateTime? startDate = null, DateTime? endDate = null, string? direction = null, long? categoryId = null, CancellationToken ct = default);
    Task<OperatingEntry?> FindOperatingEntryByIdAsync(long id, CancellationToken ct = default);
    Task AddOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default);
    Task RemoveOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default);

    // D-046 Cloudflare R2 / S3 加密全库云备份
    Task<CloudBackupConfig?> FindCloudBackupConfigAsync(CancellationToken ct = default);
    Task AddCloudBackupConfigAsync(CloudBackupConfig config, CancellationToken ct = default);
}

/// <summary>
/// 按业务用例创建短生命周期持久化会话，严禁跨界面长持有 DbContext。
/// </summary>
public interface IPersistenceSessionFactory
{
    Task<IPersistenceSession> CreateSessionAsync(CancellationToken ct = default);
}
