using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>系统配置、身份权限、客显与数据字典表映射。</summary>
internal static class SystemModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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
            entity.Property(x => x.FeedLines)
                .HasColumnName("feed_lines")
                .HasColumnType("INTEGER")
                .HasDefaultValue(4)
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

    }
}