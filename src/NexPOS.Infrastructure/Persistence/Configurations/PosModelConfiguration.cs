using Microsoft.EntityFrameworkCore;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence.Configurations;

/// <summary>收银订单、明细、支付、日志、退款幂等与单号序列表映射。</summary>
internal static class PosModelConfiguration
{
    public static void Configure(
        ModelBuilder modelBuilder,
        DecimalToFixedIntConverter moneyConverter,
        DecimalToFixedIntConverter qtyConverter)
    {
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

    }
}