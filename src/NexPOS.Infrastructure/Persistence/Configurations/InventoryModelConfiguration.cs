using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>库存单据、明细、库存流水与周转预警快照表映射。</summary>
internal static class InventoryModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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

    }
}