using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>商品品牌、分类、档案、组合套餐与等级价矩阵表映射。</summary>
internal static class GoodsModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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

    }
}