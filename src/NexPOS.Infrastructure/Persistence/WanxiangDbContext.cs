using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

using NexPOS.Infrastructure.Persistence.Configurations;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 万象收银系统主持久化上下文（仅限 Infrastructure 内部使用）。
/// </summary>
public sealed class WanxiangDbContext : DbContext
{
    public DbSet<StoreProfile> StoreProfiles => Set<StoreProfile>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<PrintConfig> PrintConfigs => Set<PrintConfig>();
    public DbSet<BrandConfig> BrandConfigs => Set<BrandConfig>();
    public DbSet<BusinessStrategy> BusinessStrategies => Set<BusinessStrategy>();
    public DbSet<CustomerDisplayConfig> CustomerDisplayConfigs => Set<CustomerDisplayConfig>();
    public DbSet<SysDict> SysDicts => Set<SysDict>();
    public DbSet<SysDictDetail> SysDictDetails => Set<SysDictDetail>();
    public DbSet<SysPermission> SysPermissions => Set<SysPermission>();

    // P2.2 商品资料域
    public DbSet<ProductBrand> ProductBrands => Set<ProductBrand>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductCombo> ProductCombos => Set<ProductCombo>();
    public DbSet<SkuLevelPrice> SkuLevelPrices => Set<SkuLevelPrice>();
    public DbSet<MemberLevel> MemberLevels => Set<MemberLevel>();

    // P2.4 会员档案
    public DbSet<MemberProfile> Members => Set<MemberProfile>();
    public DbSet<MemberBrandLevel> MemberBrandLevels => Set<MemberBrandLevel>();
    public DbSet<MemberLog> MemberLogs => Set<MemberLog>();
    public DbSet<MemberMerge> MemberMerges => Set<MemberMerge>();

    // P2.4 兼容最小表：供删除守卫、导入发券、合并与订单依赖复刻使用。
    public DbSet<MemberCoupon> MemberCoupons => Set<MemberCoupon>();
    public DbSet<RechargeOrder> RechargeOrders => Set<RechargeOrder>();
    public DbSet<MemberQuantityRight> MemberQuantityRights => Set<MemberQuantityRight>();
    public DbSet<MemberAmountRight> MemberAmountRights => Set<MemberAmountRight>();
    public DbSet<MemberTargetPlan> MemberTargetPlans => Set<MemberTargetPlan>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderItem> SalesOrderItems => Set<SalesOrderItem>();

    // P2.3 库存 / 盘点 / 流水
    public DbSet<InventoryDoc> InventoryDocs => Set<InventoryDoc>();
    public DbSet<InventoryDocItem> InventoryDocItems => Set<InventoryDocItem>();
    public DbSet<StockLog> StockLogs => Set<StockLog>();
    public DbSet<TurnoverWarningSnapshot> TurnoverWarningSnapshots => Set<TurnoverWarningSnapshot>();

    // P3 普通收银交易闭环
    public DbSet<SalesOrderPay> SalesOrderPays => Set<SalesOrderPay>();
    public DbSet<OrderLog> OrderLogs => Set<OrderLog>();
    public DbSet<RefundIdempotent> RefundIdempotents => Set<RefundIdempotent>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<MemberTransaction> MemberTransactions => Set<MemberTransaction>();

    // R3.6 会员资产与复杂权益
    public DbSet<CouponRule> CouponRules => Set<CouponRule>();
    public DbSet<BrandBenefitTier> BrandBenefitTiers => Set<BrandBenefitTier>();
    public DbSet<BrandAmountPackage> BrandAmountPackages => Set<BrandAmountPackage>();
    public DbSet<MemberQuantityRightLog> MemberQuantityRightLogs => Set<MemberQuantityRightLog>();
    public DbSet<MemberQuantityPickup> MemberQuantityPickups => Set<MemberQuantityPickup>();
    public DbSet<MemberAmountRightLog> MemberAmountRightLogs => Set<MemberAmountRightLog>();
    public DbSet<MemberAmountPickup> MemberAmountPickups => Set<MemberAmountPickup>();
    public DbSet<MemberTargetProgressLog> MemberTargetProgressLogs => Set<MemberTargetProgressLog>();

    // R3.10 NexPos云同步
    public DbSet<CloudMemberSyncOutbox> CloudMemberSyncOutboxes => Set<CloudMemberSyncOutbox>();
    public DbSet<CloudMemberSyncBootstrap> CloudMemberSyncBootstraps => Set<CloudMemberSyncBootstrap>();
    public DbSet<CloudMemberSyncConfig> CloudMemberSyncConfigs => Set<CloudMemberSyncConfig>();

    // FM-06 轻量化经营收支管理
    public DbSet<OperatingCategory> OperatingCategories => Set<OperatingCategory>();
    public DbSet<OperatingEntry> OperatingEntries => Set<OperatingEntry>();

    // D-046 加密全库云备份
    public DbSet<CloudBackupConfig> CloudBackupConfigs => Set<CloudBackupConfig>();

    public WanxiangDbContext(DbContextOptions<WanxiangDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var moneyConverter = new DecimalToFixedIntConverter(PosMath.MoneyScale);
        var qtyConverter = new DecimalToFixedIntConverter(PosMath.QuantityScale);


        SystemModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        GoodsModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        MemberModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        PosModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        InventoryModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        BenefitModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
        FinanceAndCloudModelConfiguration.Configure(modelBuilder, moneyConverter, qtyConverter);
    }
}