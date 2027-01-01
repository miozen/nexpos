using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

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

        modelBuilder.Entity<StoreProfile>(entity =>
        {
            entity.ToTable("store_profile", table =>
            {
                table.HasCheckConstraint("ck_store_profile_cash_nonneg", "cash_float_amount >= 0");
                table.HasCheckConstraint("ck_store_profile_threshold_nonneg", "default_low_stock_threshold >= 0");
            });

            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            entity.Property(x => x.StoreCode)
                .HasColumnName("store_code")
                .HasMaxLength(64)
                .IsRequired();

            entity.HasIndex(x => x.StoreCode)
                .IsUnique()
                .HasDatabaseName("uk_store_profile_code");

            entity.Property(x => x.StoreName)
                .HasColumnName("store_name")
                .HasMaxLength(128)
                .IsRequired();

            entity.Property(x => x.CashFloatAmount)
                .HasColumnName("cash_float_amount")
                .HasColumnType("INTEGER")
                .HasConversion(moneyConverter)
                .IsRequired();

            entity.Property(x => x.DefaultLowStockThreshold)
                .HasColumnName("default_low_stock_threshold")
                .HasColumnType("INTEGER")
                .HasConversion(qtyConverter)
                .IsRequired();

            entity.Property(x => x.LogoPath)
                .HasColumnName("logo_path")
                .HasMaxLength(256);

            entity.Property(x => x.IconPath)
                .HasColumnName("icon_path")
                .HasMaxLength(256);

            entity.Property(x => x.Remark)
                .HasColumnName("remark")
                .HasMaxLength(512);

            entity.Property(x => x.ContactPhone)
                .HasColumnName("contact_phone")
                .HasMaxLength(64);

            entity.Property(x => x.Address)
                .HasColumnName("address")
                .HasMaxLength(256);

            entity.Property(x => x.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .IsRequired();

            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("app_user");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            entity.Property(x => x.Username)
                .HasColumnName("username")
                .HasMaxLength(64)
                .IsRequired();
            entity.HasIndex(x => x.Username)
                .IsUnique()
                .HasDatabaseName("uk_app_user_username");

            entity.Property(x => x.DisplayName)
                .HasColumnName("display_name")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(x => x.PasswordHash)
                .HasColumnName("password_hash")
                .HasMaxLength(256)
                .IsRequired();
            entity.Property(x => x.Enabled)
                .HasColumnName("enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.IsBuiltin)
                .HasColumnName("is_builtin")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.MustChangePassword)
                .HasColumnName("must_change_password")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.LastLoginAtUtc)
                .HasColumnName("last_login_at_utc");
            entity.Property(x => x.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .IsRequired();
            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("role");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            entity.Property(x => x.RoleCode)
                .HasColumnName("role_code")
                .HasMaxLength(64)
                .IsRequired();
            entity.HasIndex(x => x.RoleCode)
                .IsUnique()
                .HasDatabaseName("uk_role_code");

            entity.Property(x => x.RoleName)
                .HasColumnName("role_name")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(x => x.Description)
                .HasColumnName("description")
                .HasMaxLength(256);
            entity.Property(x => x.IsBuiltin)
                .HasColumnName("is_builtin")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.IsAdmin)
                .HasColumnName("is_admin")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.Enabled)
                .HasColumnName("enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.ToTable("user_role");
            entity.HasKey(x => new { x.UserId, x.RoleId });

            entity.Property(x => x.UserId)
                .HasColumnName("user_id")
                .ValueGeneratedNever();
            entity.Property(x => x.RoleId)
                .HasColumnName("role_id")
                .ValueGeneratedNever();

            entity.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Role>()
                .WithMany()
                .HasForeignKey(x => x.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.ToTable("role_permission");
            entity.HasKey(x => new { x.RoleId, x.PermissionCode });

            entity.Property(x => x.RoleId)
                .HasColumnName("role_id")
                .ValueGeneratedNever();
            entity.Property(x => x.PermissionCode)
                .HasColumnName("permission_code")
                .HasMaxLength(64)
                .IsRequired()
                .ValueGeneratedNever();

            entity.HasOne<Role>()
                .WithMany()
                .HasForeignKey(x => x.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PrintConfig>(entity =>
        {
            entity.ToTable("print_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();

            entity.Property(x => x.Header)
                .HasColumnName("header")
                .HasMaxLength(128)
                .IsRequired();
            entity.Property(x => x.Phone)
                .HasColumnName("phone")
                .HasMaxLength(64);
            entity.Property(x => x.Address)
                .HasColumnName("address")
                .HasMaxLength(256);
            entity.Property(x => x.WelcomeText)
                .HasColumnName("welcome_text")
                .HasMaxLength(256);
            entity.Property(x => x.FooterText)
                .HasColumnName("footer_text")
                .HasMaxLength(256);
            entity.Property(x => x.AutoPrint)
                .HasColumnName("auto_print")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.OpenCashDrawer)
                .HasColumnName("open_cash_drawer")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<CustomerDisplayConfig>(entity =>
        {
            entity.ToTable("customer_display_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();
            entity.Property(x => x.WelcomeText)
                .HasColumnName("welcome_text")
                .HasMaxLength(128)
                .IsRequired();
            entity.Property(x => x.PromoThreshold)
                .HasColumnName("promo_threshold")
                .HasMaxLength(256)
                .IsRequired();
            entity.Property(x => x.PromoTemplate)
                .HasColumnName("promo_template")
                .HasMaxLength(512)
                .IsRequired();
            entity.Property(x => x.PaymentCodes)
                .HasColumnName("payment_codes")
                .HasMaxLength(128)
                .IsRequired();
            entity.Property(x => x.Enabled)
                .HasColumnName("enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.IntervalSeconds)
                .HasColumnName("interval_seconds")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.LibraryJson)
                .HasColumnName("library_json")
                .HasColumnType("TEXT")
                .IsRequired();
            entity.Property(x => x.PlaylistJson)
                .HasColumnName("playlist_json")
                .HasColumnType("TEXT")
                .IsRequired();
            entity.Property(x => x.PaymentQrCodesJson)
                .HasColumnName("payment_qr_codes_json")
                .HasColumnType("TEXT")
                .IsRequired();
            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<SysDict>(entity =>
        {
            entity.ToTable("sys_dict");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.DictName).HasColumnName("dict_name").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.DictName).IsUnique().HasDatabaseName("uk_sys_dict_name");
            entity.Property(x => x.DictDesc).HasColumnName("dict_desc").HasMaxLength(256);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<SysDictDetail>(entity =>
        {
            entity.ToTable("sys_dict_detail");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Dict).HasColumnName("dict").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.Dict).HasDatabaseName("ix_sys_dict_detail_dict");
            entity.Property(x => x.Value).HasColumnName("value").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CnDesc).HasColumnName("cn_desc").HasMaxLength(256).IsRequired();
            entity.Property(x => x.EnDesc).HasColumnName("en_desc").HasMaxLength(256);
            entity.Property(x => x.Sort).HasColumnName("sort").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.Hidden).HasColumnName("hidden").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<SysPermission>(entity =>
        {
            entity.ToTable("sys_permission");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.PermissionName).HasColumnName("permission_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.PermissionType).HasColumnName("permission_type").HasMaxLength(16).IsRequired();
            entity.Property(x => x.ParentId).HasColumnName("parent_id").HasColumnType("INTEGER").IsRequired();
            entity.HasIndex(x => x.ParentId).HasDatabaseName("ix_sys_permission_parent");
            entity.Property(x => x.Icon).HasColumnName("icon").HasMaxLength(64);
            entity.Property(x => x.Permission).HasColumnName("permission").HasMaxLength(64);
            entity.Property(x => x.RouterPath).HasColumnName("router_path").HasMaxLength(128);
            entity.Property(x => x.ComponentName).HasColumnName("component_name").HasMaxLength(64);
            entity.Property(x => x.ComponentPath).HasColumnName("component_path").HasMaxLength(128);
            entity.Property(x => x.Sort).HasColumnName("sort").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.Hidden).HasColumnName("hidden").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<BrandConfig>(entity =>
        {
            entity.ToTable("brand_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedOnAdd();

            entity.Property(x => x.BrandCode)
                .HasColumnName("brand_code")
                .HasMaxLength(64)
                .IsRequired();
            entity.HasIndex(x => x.BrandCode)
                .IsUnique()
                .HasDatabaseName("uk_brand_config_code");

            entity.Property(x => x.BrandName)
                .HasColumnName("brand_name")
                .HasMaxLength(128)
                .IsRequired();
            entity.Property(x => x.CouponEnabled)
                .HasColumnName("coupon_enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<BusinessStrategy>(entity =>
        {
            entity.ToTable("business_strategy");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();

            entity.Property(x => x.LowStockAlertEnabled)
                .HasColumnName("low_stock_alert_enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.DailyBackupTime)
                .HasColumnName("daily_backup_time")
                .HasMaxLength(5)
                .IsRequired();
            entity.Property(x => x.SnapshotRefreshMinutes)
                .HasColumnName("snapshot_refresh_minutes")
                .IsRequired();
            entity.Property(x => x.CloudSyncEnabled)
                .HasColumnName("cloud_sync_enabled")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.TrafficOrderThreshold)
                .HasColumnName("traffic_order_threshold")
                .HasColumnType("INTEGER")
                .HasConversion(moneyConverter)
                .IsRequired();
            entity.Property(x => x.TrafficValueThreshold)
                .HasColumnName("traffic_value_threshold")
                .HasColumnType("INTEGER")
                .HasConversion(moneyConverter)
                .IsRequired();
            entity.Property(x => x.TurnoverLeadTime)
                .HasColumnName("turnover_lead_time")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.TurnoverTargetDays)
                .HasColumnName("turnover_target_days")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.DeadStockDays)
                .HasColumnName("dead_stock_days")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.WeeklyAnalysisDays)
                .HasColumnName("weekly_analysis_days")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.MonthlyAnalysisDays)
                .HasColumnName("monthly_analysis_days")
                .HasColumnType("INTEGER")
                .IsRequired();
            entity.Property(x => x.UpdatedAtUtc)
                .HasColumnName("updated_at_utc")
                .IsRequired();
        });

        modelBuilder.Entity<ProductBrand>(entity =>
        {
            entity.ToTable("product_brand");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(16).IsRequired();
            entity.HasIndex(x => x.Name).IsUnique().HasDatabaseName("uk_product_brand_name");
            entity.Property(x => x.Logo).HasColumnName("logo").HasMaxLength(255);
            entity.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(x => x.CouponEnabled).HasColumnName("coupon_enabled").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.LevelCodes).HasColumnName("level_codes").HasMaxLength(512).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<MemberLevel>(entity =>
        {
            entity.ToTable("member_level");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.LevelCode).HasColumnName("level_code").HasMaxLength(32).IsRequired();
            entity.HasIndex(x => x.LevelCode).IsUnique().HasDatabaseName("uk_member_level_code");
            entity.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.SortOrder).HasColumnName("sort_order").IsRequired();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<ProductCategory>(entity =>
        {
            entity.ToTable("product_category");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.ParentId).HasColumnName("parent_id").IsRequired();
            entity.HasIndex(x => x.ParentId).HasDatabaseName("ix_product_category_parent");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(16).IsRequired();
            entity.Property(x => x.Icon).HasColumnName("icon").HasMaxLength(255);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("product", table =>
            {
                table.HasCheckConstraint("ck_product_purchase_nonneg", "purchase_price >= 0");
                table.HasCheckConstraint("ck_product_sale_nonneg", "sale_price >= 0");
                table.HasCheckConstraint("ck_product_stock_nonneg", "stock >= 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.BrandId).HasColumnName("brand_id");
            entity.HasIndex(x => x.BrandId).HasDatabaseName("ix_product_brand");
            entity.Property(x => x.CategoryId).HasColumnName("category_id");
            entity.HasIndex(x => x.CategoryId).HasDatabaseName("ix_product_category");
            entity.Property(x => x.Barcode).HasColumnName("barcode").HasMaxLength(128).IsRequired();
            entity.HasIndex(x => x.Barcode).IsUnique().HasDatabaseName("uk_product_barcode");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Pinyin).HasColumnName("pinyin").HasMaxLength(255);
            entity.Property(x => x.Pic).HasColumnName("pic").HasMaxLength(128);
            entity.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(16);
            entity.Property(x => x.Size).HasColumnName("size").HasMaxLength(32);
            entity.Property(x => x.Description).HasColumnName("description").HasMaxLength(255);

            entity.Property(x => x.PurchasePrice).HasColumnName("purchase_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.VipPrice).HasColumnName("vip_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Coupon).HasColumnName("coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.AvgCostPrice).HasColumnName("avg_cost_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.LastPurchasePrice).HasColumnName("last_purchase_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Stock).HasColumnName("stock").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();

            entity.Property(x => x.Sales).HasColumnName("sales").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            entity.Property(x => x.IsDiscountParticipable).HasColumnName("is_discount_participable").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.MnemonicCode).HasColumnName("mnemonic_code").HasMaxLength(50);
            entity.Property(x => x.IsCombo).HasColumnName("is_combo").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

            entity.HasOne<ProductBrand>().WithMany().HasForeignKey(x => x.BrandId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ProductCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ProductCombo>(entity =>
        {
            entity.ToTable("product_combo");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.ComboGoodsId).HasColumnName("combo_goods_id").IsRequired();
            entity.HasIndex(x => x.ComboGoodsId).HasDatabaseName("ix_product_combo_goods");
            entity.Property(x => x.SubGoodsId).HasColumnName("sub_goods_id").IsRequired();
            entity.Property(x => x.SubGoodsQty).HasColumnName("sub_goods_qty").IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

            entity.HasOne<Product>().WithMany().HasForeignKey(x => x.ComboGoodsId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Product>().WithMany().HasForeignKey(x => x.SubGoodsId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SkuLevelPrice>(entity =>
        {
            entity.ToTable("sku_level_price", table =>
            {
                table.HasCheckConstraint("ck_sku_level_price_nonneg", "member_price >= 0 AND member_coupon >= 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.SkuId).HasColumnName("sku_id").IsRequired();
            entity.Property(x => x.LevelCode).HasColumnName("level_code").HasMaxLength(50).IsRequired();
            entity.HasIndex(x => new { x.SkuId, x.LevelCode }).IsUnique().HasDatabaseName("uk_sku_level_price");
            entity.Property(x => x.MemberPrice).HasColumnName("member_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.MemberCoupon).HasColumnName("member_coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

            entity.HasOne<Product>().WithMany().HasForeignKey(x => x.SkuId).OnDelete(DeleteBehavior.Cascade);
        });

        // ---- P2.4 会员档案 ----

        modelBuilder.Entity<MemberProfile>(entity =>
        {
            entity.ToTable("member_profile");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(24).IsRequired();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(24).IsRequired();
            entity.Property(x => x.Type).HasColumnName("type").HasMaxLength(10).IsRequired();
            entity.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(24).IsRequired();
            entity.Property(x => x.Balance).HasColumnName("balance").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Coupon).HasColumnName("coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Province).HasColumnName("province").HasMaxLength(24).IsRequired();
            entity.Property(x => x.City).HasColumnName("city").HasMaxLength(24).IsRequired();
            entity.Property(x => x.District).HasColumnName("district").HasMaxLength(24).IsRequired();
            entity.Property(x => x.Address).HasColumnName("address").HasMaxLength(255).IsRequired();
            entity.Property(x => x.ConsumeAmount).HasColumnName("consume_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ConsumeCoupon).HasColumnName("consume_coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ConsumeTimes).HasColumnName("consume_times").IsRequired();
            entity.Property(x => x.CancelTimes).HasColumnName("cancel_times").IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255).IsRequired();
            entity.Property(x => x.Deleted).HasColumnName("deleted").HasColumnType("INTEGER").IsRequired();
            entity.Property(x => x.CreateBy).HasColumnName("create_by").HasMaxLength(32).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateBy).HasColumnName("update_by").HasMaxLength(32).IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.LegacyLevelId).HasColumnName("legacy_level_id");
            entity.Property(x => x.LastVisitTime).HasColumnName("last_visit_time").HasColumnType("TEXT");
            entity.Property(x => x.MergedToMemberId).HasColumnName("merged_to_member_id");
            entity.Property(x => x.MergedTime).HasColumnName("merged_time").HasColumnType("TEXT");
            entity.HasIndex(x => x.Code).HasDatabaseName("ix_member_profile_code");
            entity.HasIndex(x => x.Phone).HasDatabaseName("ix_member_profile_phone");
            entity.HasIndex(x => x.UpdateTime).HasDatabaseName("ix_member_profile_update_time");
        });

        modelBuilder.Entity<MemberBrandLevel>(entity =>
        {
            entity.ToTable("member_brand_level");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.Brand).HasColumnName("brand").HasMaxLength(50).IsRequired();
            entity.Property(x => x.LevelCode).HasColumnName("level_code").HasMaxLength(50).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.MemberId, x.Brand }).IsUnique().HasDatabaseName("uk_member_brand_level");
        });

        modelBuilder.Entity<MemberLog>(entity =>
        {
            entity.ToTable("member_log");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_log_member");
            entity.Property(x => x.MemberName).HasColumnName("member_name").HasMaxLength(64);
            entity.Property(x => x.MemberPhone).HasColumnName("member_phone").HasMaxLength(20);
            entity.Property(x => x.Type).HasColumnName("type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.OperateType).HasColumnName("operate_type").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.AfterAmount).HasColumnName("after_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateBy).HasColumnName("create_by").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.MemberId, x.Type, x.CreateTime }).HasDatabaseName("ix_member_log_type_time");
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64);
            entity.Property(x => x.RealAmount).HasColumnName("real_amount").HasColumnType("INTEGER").HasConversion(moneyConverter);
        });

        modelBuilder.Entity<MemberMerge>(entity =>
        {
            entity.ToTable("member_merge");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MergeNo).HasColumnName("merge_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.MergeNo).IsUnique().HasDatabaseName("uk_member_merge_no");
            entity.Property(x => x.SourceMemberId).HasColumnName("source_member_id").IsRequired();
            entity.HasIndex(x => x.SourceMemberId).IsUnique().HasDatabaseName("uk_member_merge_source");
            entity.Property(x => x.TargetMemberId).HasColumnName("target_member_id").IsRequired();
            entity.HasIndex(x => new { x.TargetMemberId, x.CreateTime }).HasDatabaseName("ix_member_merge_target_time");
            entity.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(255).IsRequired();
            entity.Property(x => x.SourceBalanceBefore).HasColumnName("source_balance_before").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.TargetBalanceBefore).HasColumnName("target_balance_before").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.TransferredBalance).HasColumnName("transferred_balance").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.TransferredUnusedCouponCount).HasColumnName("transferred_unused_coupon_count").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.CompleteTime).HasColumnName("complete_time").HasColumnType("TEXT");
        });

        modelBuilder.Entity<MemberCoupon>(entity =>
        {
            entity.ToTable("member_coupon");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_coupon_member");
            entity.Property(x => x.RuleId).HasColumnName("rule_id").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.GetTime).HasColumnName("get_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64);
            entity.Property(x => x.UseTime).HasColumnName("use_time").HasColumnType("TEXT");
            entity.HasIndex(x => x.OrderNo).HasDatabaseName("ix_member_coupon_order_no");
            entity.Property(x => x.SourceOrderNo).HasColumnName("source_order_no").HasMaxLength(64);
            entity.HasIndex(x => x.SourceOrderNo).HasDatabaseName("ix_member_coupon_source_order_no");
        });

        modelBuilder.Entity<RechargeOrder>(entity =>
        {
            entity.ToTable("recharge_order");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.OrderNo).IsUnique().HasDatabaseName("uk_recharge_order_no");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_recharge_order_member");
            entity.Property(x => x.Type).HasColumnName("type").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.GiftCoupon).HasColumnName("gift_coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.RealAmount).HasColumnName("real_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberQuantityRight>(entity =>
        {
            entity.ToTable("member_quantity_right");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_quantity_right_member");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.BrandId).HasColumnName("brand_id").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.TierId).HasColumnName("tier_id");
            entity.Property(x => x.TierName).HasColumnName("tier_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.GoodsId).HasColumnName("goods_id");
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(128).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.TotalQty).HasColumnName("total_qty").HasColumnType("INTEGER").HasConversion(qtyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.RemainingQty).HasColumnName("remaining_qty").HasColumnType("INTEGER").HasConversion(qtyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.PayAmount).HasColumnName("pay_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.RequestNo).HasColumnName("request_no").HasMaxLength(64);
            entity.HasIndex(x => x.RequestNo).IsUnique().HasDatabaseName("uk_member_qty_right_request_no");
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberAmountRight>(entity =>
        {
            entity.ToTable("member_amount_right");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_amount_right_member");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.BrandId).HasColumnName("brand_id").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.PackageId).HasColumnName("package_id");
            entity.Property(x => x.PackageName).HasColumnName("package_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.TotalAmount).HasColumnName("total_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.RemainingAmount).HasColumnName("remaining_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.PayAmount).HasColumnName("pay_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.RequestNo).HasColumnName("request_no").HasMaxLength(64);
            entity.HasIndex(x => x.RequestNo).IsUnique().HasDatabaseName("uk_member_amt_right_request_no");
            entity.Property(x => x.PaymentsJson).HasColumnName("payments_json").HasColumnType("TEXT");
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberTargetPlan>(entity =>
        {
            entity.ToTable("member_target_plan");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_target_plan_member");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(x => x.BrandId).HasColumnName("brand_id").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.TierId).HasColumnName("tier_id");
            entity.Property(x => x.PlanName).HasColumnName("plan_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.TargetAmount).HasColumnName("target_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.CurrentAmount).HasColumnName("current_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).HasDefaultValue(0m).IsRequired();
            entity.Property(x => x.UpgradeLevelCode).HasColumnName("upgrade_level_code").HasMaxLength(32).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
            entity.Property(x => x.AchievedTime).HasColumnName("achieved_time").HasColumnType("TEXT");
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<SalesOrder>(entity =>
        {
            entity.ToTable("sales_order", table =>
            {
                table.HasCheckConstraint("ck_sales_order_amount_nonneg",
                    "cost_amount >= 0 AND total_amount >= 0 AND pay_amount >= 0 AND final_sales_amount >= 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.OrderNo).IsUnique().HasDatabaseName("uk_sales_order_no");
            entity.Property(x => x.RequestNo).HasColumnName("request_no").HasMaxLength(64);
            entity.HasIndex(x => x.RequestNo).IsUnique().HasDatabaseName("uk_sales_order_request_no");
            entity.Property(x => x.MemberName).HasColumnName("member_name").HasMaxLength(24).IsRequired();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_sales_order_member");
            entity.Property(x => x.Vip).HasColumnName("vip").IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.HasIndex(x => x.PaymentTime).HasDatabaseName("ix_sales_order_payment_time");
            entity.Property(x => x.Contact).HasColumnName("contact").HasMaxLength(24);
            entity.Property(x => x.Province).HasColumnName("province").HasMaxLength(24);
            entity.Property(x => x.City).HasColumnName("city").HasMaxLength(24);
            entity.Property(x => x.District).HasColumnName("district").HasMaxLength(24);
            entity.Property(x => x.Address).HasColumnName("address").HasMaxLength(255);
            entity.Property(x => x.CostAmount).HasColumnName("cost_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.TotalAmount).HasColumnName("total_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PayAmount).HasColumnName("pay_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.CouponAmount).HasColumnName("coupon_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.FinalSalesAmount).HasColumnName("final_sales_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.UseVoucherAmount).HasColumnName("use_voucher_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ManualDiscountAmount).HasColumnName("manual_discount_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.RetailAmount).HasColumnName("retail_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.MemberAmount).HasColumnName("member_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PrivilegeAmount).HasColumnName("privilege_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ActualCouponDeduct).HasColumnName("actual_coupon_deduct").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.WaivedCouponAmount).HasColumnName("waived_coupon_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.RefundReason).HasColumnName("refund_reason").HasMaxLength(255);
            entity.Property(x => x.PaymentTime).HasColumnName("payment_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.CompletionTime).HasColumnName("completion_time").HasColumnType("TEXT");
            entity.Property(x => x.CreateBy).HasColumnName("create_by").HasMaxLength(32);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT");
        });

        modelBuilder.Entity<SalesOrderItem>(entity =>
        {
            entity.ToTable("sales_order_item");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.OrderNo).HasDatabaseName("ix_sales_order_item_no");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            entity.Property(x => x.GoodsId).HasColumnName("goods_id").IsRequired();
            entity.Property(x => x.BrandId).HasColumnName("brand_id");
            entity.Property(x => x.GoodsBarcode).HasColumnName("goods_barcode").HasMaxLength(32).IsRequired();
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(255).IsRequired();
            entity.Property(x => x.GoodsPrice).HasColumnName("goods_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PurchasePrice).HasColumnName("purchase_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.VipPrice).HasColumnName("vip_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Coupon).HasColumnName("coupon").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.ReturnQuantity).HasColumnName("return_quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.CategoryId).HasColumnName("category_id");
            entity.Property(x => x.CategoryName).HasColumnName("category_name").HasMaxLength(128);
        });

        modelBuilder.Entity<SalesOrderPay>(entity =>
        {
            entity.ToTable("sales_order_pay", table =>
            {
                table.HasCheckConstraint("ck_sales_order_pay_nonneg",
                    "original_amount >= 0 AND net_amount >= 0 AND change_allocated >= 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.OrderNo).HasDatabaseName("ix_sales_order_pay_order_no");
            entity.Property(x => x.PayMethodCode).HasColumnName("pay_method_code").HasMaxLength(50).IsRequired();
            entity.Property(x => x.PayMethodName).HasColumnName("pay_method_name").HasMaxLength(50).IsRequired();
            entity.Property(x => x.PayTag).HasColumnName("pay_tag").HasMaxLength(32);
            entity.Property(x => x.OriginalAmount).HasColumnName("original_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.NetAmount).HasColumnName("net_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ChangeAllocated).HasColumnName("change_allocated").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PayAmount).HasColumnName("pay_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<OrderLog>(entity =>
        {
            entity.ToTable("order_log");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.OrderId).HasColumnName("order_id").IsRequired();
            entity.HasIndex(x => x.OrderId).HasDatabaseName("ix_order_log_order_id");
            entity.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000).IsRequired();
            entity.Property(x => x.CreateBy).HasColumnName("create_by").HasMaxLength(32);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<RefundIdempotent>(entity =>
        {
            entity.ToTable("refund_idempotent");
            entity.HasKey(x => new { x.ReqId, x.BizType });
            entity.Property(x => x.ReqId).HasColumnName("req_id").HasMaxLength(64).IsRequired();
            entity.Property(x => x.BizType).HasColumnName("biz_type").HasMaxLength(32).IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<DocumentSequence>(entity =>
        {
            entity.ToTable("document_sequence", table =>
            {
                table.HasCheckConstraint("ck_document_sequence_value", "sequence_value >= 1 AND sequence_value <= 9999");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.DocumentPrefix).HasColumnName("document_prefix").HasMaxLength(12).IsRequired();
            entity.Property(x => x.BusinessDate).HasColumnName("business_date").HasMaxLength(8).IsRequired();
            entity.HasIndex(x => new { x.DocumentPrefix, x.BusinessDate }).IsUnique().HasDatabaseName("uk_document_sequence");
            entity.Property(x => x.SequenceValue).HasColumnName("sequence_value").IsRequired();
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberTransaction>(entity =>
        {
            entity.ToTable("member_transaction");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).HasDatabaseName("ix_member_transaction_member");
            entity.HasIndex(x => x.CreateTime).HasDatabaseName("ix_member_transaction_time");
            entity.Property(x => x.Type).HasColumnName("type").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.BalanceAfter).HasColumnName("balance_after").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64);
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<InventoryDoc>(entity =>
        {
            entity.ToTable("inventory_doc");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.DocNo).HasColumnName("doc_no").HasMaxLength(32).IsRequired();
            entity.HasIndex(x => x.DocNo).IsUnique().HasDatabaseName("uk_inventory_doc_no");
            entity.Property(x => x.DocType).HasColumnName("doc_type").HasMaxLength(32).IsRequired();
            entity.Property(x => x.TotalQty).HasColumnName("total_qty").IsRequired();
            entity.Property(x => x.TotalAmount).HasColumnName("total_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Operator).HasColumnName("operator").HasMaxLength(64);
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<InventoryDocItem>(entity =>
        {
            entity.ToTable("inventory_doc_item");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.DocNo).HasColumnName("doc_no").HasMaxLength(32).IsRequired();
            entity.HasIndex(x => x.DocNo).HasDatabaseName("ix_inventory_doc_item_doc_no");
            entity.Property(x => x.GoodsId).HasColumnName("goods_id").IsRequired();
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(128);
            entity.Property(x => x.Barcode).HasColumnName("barcode").HasMaxLength(64);
            entity.Property(x => x.ChangeQty).HasColumnName("change_qty").IsRequired();
            entity.Property(x => x.CostPrice).HasColumnName("cost_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PreStock).HasColumnName("pre_stock").IsRequired();
            entity.Property(x => x.AfterStock).HasColumnName("after_stock").IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<StockLog>(entity =>
        {
            entity.ToTable("stock_log", table =>
            {
                table.HasCheckConstraint("ck_stock_log_type_nonempty", "length(type) > 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.GoodsId).HasColumnName("goods_id").IsRequired();
            entity.HasIndex(x => x.GoodsId).HasDatabaseName("ix_stock_log_goods");
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(255).IsRequired();
            entity.Property(x => x.GoodsBarcode).HasColumnName("goods_barcode").HasMaxLength(100);
            entity.Property(x => x.Type).HasColumnName("type").HasMaxLength(50).IsRequired();
            entity.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.AfterQuantity).HasColumnName("after_quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.OrderNo).HasColumnName("order_no").HasMaxLength(64);
            entity.HasIndex(x => x.OrderNo).HasDatabaseName("ix_stock_log_order_no");
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.Creator).HasColumnName("creator").HasMaxLength(64);
            entity.Property(x => x.CostPriceSnapshot).HasColumnName("cost_price_snapshot").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ImpactAmount).HasColumnName("impact_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            entity.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_stock_log_created_at");
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        });

        modelBuilder.Entity<TurnoverWarningSnapshot>(entity =>
        {
            entity.ToTable("turnover_warning_snapshot");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.SnapshotDate).HasColumnName("snapshot_date").IsRequired();
            entity.HasIndex(x => x.SnapshotDate)
                .IsUnique()
                .HasDatabaseName("uk_turnover_warning_snapshot_date");
            entity.Property(x => x.ReplenishCount).HasColumnName("replenish_count").IsRequired();
            entity.Property(x => x.DeadStockCount).HasColumnName("dead_stock_count").IsRequired();
            entity.Property(x => x.TopReplenishGoods).HasColumnName("top_replenish_goods").HasMaxLength(512).IsRequired();
            entity.Property(x => x.TopDeadStockGoods).HasColumnName("top_dead_stock_goods").HasMaxLength(512).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        });

        modelBuilder.Entity<CouponRule>(entity =>
        {
            entity.ToTable("coupon_rule");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.ThresholdAmount).HasColumnName("threshold_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.DiscountAmount).HasColumnName("discount_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.ValidDays).HasColumnName("valid_days").IsRequired();
            entity.Property(x => x.Enabled).HasColumnName("enabled").IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<BrandBenefitTier>(entity =>
        {
            entity.ToTable("brand_benefit_tier");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.BrandId).HasColumnName("brand_id").IsRequired();
            entity.HasIndex(x => x.BrandId).HasDatabaseName("ix_brand_benefit_tier_brand");
            entity.Property(x => x.BenefitType).HasColumnName("benefit_type").HasMaxLength(24).IsRequired();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.TargetQuantity).HasColumnName("target_quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.TargetAmount).HasColumnName("target_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.UpgradeLevelCode).HasColumnName("upgrade_level_code").HasMaxLength(32);
            entity.Property(x => x.Enabled).HasColumnName("enabled").IsRequired();
            entity.Property(x => x.SortOrder).HasColumnName("sort_order").IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<BrandAmountPackage>(entity =>
        {
            entity.ToTable("brand_amount_package");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.BrandId).HasColumnName("brand_id").IsRequired();
            entity.HasIndex(x => x.BrandId).HasDatabaseName("ix_brand_amount_package_brand");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.FaceAmount).HasColumnName("face_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.SalePrice).HasColumnName("sale_price").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.Enabled).HasColumnName("enabled").IsRequired();
            entity.Property(x => x.SortOrder).HasColumnName("sort_order").IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberQuantityRightLog>(entity =>
        {
            entity.ToTable("member_quantity_right_log");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.RightId).HasColumnName("right_id").IsRequired();
            entity.HasIndex(x => x.RightId).HasDatabaseName("ix_member_qty_right_log_right");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.OperateType).HasColumnName("operate_type").HasMaxLength(24).IsRequired();
            entity.Property(x => x.DeltaQty).HasColumnName("delta_qty").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.AfterQty).HasColumnName("after_qty").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.RefNo).HasColumnName("ref_no").HasMaxLength(64);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberQuantityPickup>(entity =>
        {
            entity.ToTable("member_quantity_pickup");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.PickupNo).HasColumnName("pickup_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.PickupNo).IsUnique().HasDatabaseName("uk_member_qty_pickup_no");
            entity.Property(x => x.RightId).HasColumnName("right_id").IsRequired();
            entity.HasIndex(x => x.RightId).HasDatabaseName("ix_member_qty_pickup_right");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.GoodsId).HasColumnName("goods_id").IsRequired();
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(128).IsRequired();
            entity.Property(x => x.GoodsBarcode).HasColumnName("goods_barcode").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.ReturnedQuantity).HasColumnName("returned_quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberAmountRightLog>(entity =>
        {
            entity.ToTable("member_amount_right_log");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.RightId).HasColumnName("right_id").IsRequired();
            entity.HasIndex(x => x.RightId).HasDatabaseName("ix_member_amt_right_log_right");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.OperateType).HasColumnName("operate_type").HasMaxLength(24).IsRequired();
            entity.Property(x => x.DeltaAmount).HasColumnName("delta_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.AfterAmount).HasColumnName("after_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.RefNo).HasColumnName("ref_no").HasMaxLength(64);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberAmountPickup>(entity =>
        {
            entity.ToTable("member_amount_pickup");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.PickupNo).HasColumnName("pickup_no").HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.PickupNo).IsUnique().HasDatabaseName("uk_member_amt_pickup_no");
            entity.Property(x => x.RightId).HasColumnName("right_id").IsRequired();
            entity.HasIndex(x => x.RightId).HasDatabaseName("ix_member_amt_pickup_right");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.GoodsId).HasColumnName("goods_id").IsRequired();
            entity.Property(x => x.GoodsName).HasColumnName("goods_name").HasMaxLength(128).IsRequired();
            entity.Property(x => x.GoodsBarcode).HasColumnName("goods_barcode").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("INTEGER").HasConversion(qtyConverter).IsRequired();
            entity.Property(x => x.GoodsAmount).HasColumnName("goods_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.DeductedRightAmount).HasColumnName("deducted_right_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.MakeupPayAmount).HasColumnName("makeup_pay_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.MakeupPayMethod).HasColumnName("makeup_pay_method").HasMaxLength(32);
            entity.Property(x => x.PaymentsJson).HasColumnName("payments_json").HasColumnType("TEXT");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(24).IsRequired();
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<MemberTargetProgressLog>(entity =>
        {
            entity.ToTable("member_target_progress_log");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.PlanId).HasColumnName("plan_id").IsRequired();
            entity.HasIndex(x => x.PlanId).HasDatabaseName("ix_member_target_log_plan");
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(x => x.Action).HasColumnName("action").HasMaxLength(32).HasDefaultValue(MemberTargetProgressLog.ActionSaleContribution).IsRequired();
            entity.Property(x => x.DeltaAmount).HasColumnName("delta_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.AfterAmount).HasColumnName("after_amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.RefOrderNo).HasColumnName("ref_order_no").HasMaxLength(64);
            entity.HasIndex(x => x.RefOrderNo).HasDatabaseName("ix_member_target_log_ref_order");
            entity.Property(x => x.RequestNo).HasColumnName("request_no").HasMaxLength(64);
            entity.HasIndex(x => x.RequestNo).HasDatabaseName("ix_member_target_log_req_no");
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(255);
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<CloudMemberSyncOutbox>(entity =>
        {
            entity.ToTable("cloud_member_sync_outbox");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.MemberId).HasColumnName("member_id").IsRequired();
            entity.HasIndex(x => x.MemberId).IsUnique().HasDatabaseName("uk_cloud_member_sync_outbox_member");
            entity.Property(x => x.Operation).HasColumnName("operation").HasMaxLength(16).IsRequired();
            entity.Property(x => x.SnapshotVersion).HasColumnName("snapshot_version").HasDefaultValue(1L).IsRequired();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).HasDefaultValue(CloudMemberSyncOutbox.StatusPending).IsRequired();
            entity.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
            entity.Property(x => x.NextRetryAt).HasColumnName("next_retry_at").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.ProcessingAt).HasColumnName("processing_at").HasColumnType("TEXT");
            entity.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
            entity.Property(x => x.SentAt).HasColumnName("sent_at").HasColumnType("TEXT");
            entity.Property(x => x.CreateTime).HasColumnName("create_time").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.Status, x.NextRetryAt, x.Id }).HasDatabaseName("idx_cloud_member_sync_outbox_dispatch");
            entity.HasIndex(x => new { x.Status, x.ProcessingAt }).HasDatabaseName("idx_cloud_member_sync_outbox_processing");
        });

        modelBuilder.Entity<CloudMemberSyncBootstrap>(entity =>
        {
            entity.ToTable("cloud_member_sync_bootstrap");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).HasDefaultValue(CloudMemberSyncBootstrap.StatusPending).IsRequired();
            entity.HasIndex(x => x.Status).HasDatabaseName("idx_cloud_member_sync_bootstrap_status");
            entity.Property(x => x.CursorMemberId).HasColumnName("cursor_member_id").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.TotalEnqueued).HasColumnName("total_enqueued").HasDefaultValue(0L).IsRequired();
            entity.Property(x => x.StartedAt).HasColumnName("started_at").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("TEXT");
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<CloudMemberSyncConfig>(entity =>
        {
            entity.ToTable("cloud_member_sync_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(255);
            entity.Property(x => x.StoreId).HasColumnName("store_id").HasMaxLength(64).HasDefaultValue(CloudMemberSyncConfig.DefaultStoreId).IsRequired();
            entity.Property(x => x.SigningSecretBase64).HasColumnName("signing_secret_base64").HasMaxLength(512);
            entity.Property(x => x.SearchHmacSecretBase64).HasColumnName("search_hmac_secret_base64").HasMaxLength(512);
            entity.Property(x => x.InitialBackfillBatchSize).HasColumnName("initial_backfill_batch_size").HasDefaultValue(CloudMemberSyncConfig.DefaultBackfillBatchSize).IsRequired();
            entity.Property(x => x.UpdateTime).HasColumnName("update_time").HasColumnType("TEXT").IsRequired();
        });

        modelBuilder.Entity<OperatingCategory>(entity =>
        {
            entity.ToTable("operating_category");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(16).IsRequired();
            entity.Property(x => x.IsSystem).HasColumnName("is_system").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.IsFixedMonthly).HasColumnName("is_fixed_monthly").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Sort).HasColumnName("sort").HasDefaultValue(0).IsRequired();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(true).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.Direction, x.Name }).IsUnique().HasDatabaseName("uk_operating_category_dir_name");
        });

        modelBuilder.Entity<OperatingEntry>(entity =>
        {
            entity.ToTable("operating_entry", table =>
            {
                table.HasCheckConstraint("ck_operating_entry_amount_pos", "amount > 0");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.BusinessDate).HasColumnName("business_date").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.Direction).HasColumnName("direction").HasMaxLength(16).IsRequired();
            entity.Property(x => x.CategoryId).HasColumnName("category_id").IsRequired();
            entity.Property(x => x.CategoryName).HasColumnName("category_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.Amount).HasColumnName("amount").HasColumnType("INTEGER").HasConversion(moneyConverter).IsRequired();
            entity.Property(x => x.PayMethod).HasColumnName("pay_method").HasMaxLength(32).IsRequired();
            entity.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(120).IsRequired();
            entity.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(500);
            entity.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64).IsRequired();
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
            entity.HasIndex(x => new { x.BusinessDate, x.Direction }).HasDatabaseName("idx_operating_entry_date_dir");
            entity.HasIndex(x => x.CategoryId).HasDatabaseName("idx_operating_entry_category");
        });

        modelBuilder.Entity<CloudBackupConfig>(entity =>
        {
            entity.ToTable("cloud_backup_config");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(x => x.Enabled).HasColumnName("enabled").HasDefaultValue(false).IsRequired();
            entity.Property(x => x.Protocol).HasColumnName("protocol").HasMaxLength(16).HasDefaultValue(CloudBackupConfig.ProtocolWebDav).IsRequired();
            entity.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(500).IsRequired();
            entity.Property(x => x.BucketName).HasColumnName("bucket_name").HasMaxLength(128).IsRequired();
            entity.Property(x => x.KeyPrefix).HasColumnName("key_prefix").HasMaxLength(128).IsRequired();
            entity.Property(x => x.AccessKeyId).HasColumnName("access_key_id").HasMaxLength(256).IsRequired();
            entity.Property(x => x.SecretAccessKey).HasColumnName("secret_access_key").HasMaxLength(512).IsRequired();
            entity.Property(x => x.EncryptionPassphrase).HasColumnName("encryption_passphrase").HasMaxLength(512).IsRequired();
            entity.Property(x => x.RetentionCount).HasColumnName("retention_count").HasDefaultValue(30).IsRequired();
            entity.Property(x => x.LastSuccessAtUtc).HasColumnName("last_success_at_utc").HasColumnType("TEXT");
            entity.Property(x => x.LastUploadedFileName).HasColumnName("last_uploaded_file_name").HasMaxLength(255);
            entity.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("TEXT").IsRequired();
            entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("TEXT").IsRequired();
        });
    }
}
