using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>满减券规则、品牌权益档位/包模板与权益流水/提货表映射。</summary>
internal static class BenefitModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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

    }
}