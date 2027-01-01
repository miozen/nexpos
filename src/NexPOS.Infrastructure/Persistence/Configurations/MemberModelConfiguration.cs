using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>会员档案、品牌等级、资产日志、合并、储值与权益主表映射。</summary>
internal static class MemberModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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

    }
}