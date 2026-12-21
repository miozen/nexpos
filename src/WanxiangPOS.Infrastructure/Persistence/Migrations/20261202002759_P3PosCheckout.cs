using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WanxiangPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// P3 普通收银交易闭环：扩展 P2.4 最小 sales_order/sales_order_item，新建支付/日志/幂等/日序列/会员资金流水表。
    /// 单店去租户；金额 INTEGER×100（scale=2）、数量 INTEGER×1000（scale=3）；不重建/覆盖既有表，不覆盖门店档案与账号数据。
    /// </summary>
    public partial class P3PosCheckout : Migration
    {
        private static readonly DateTime DefaultTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ===== 扩展 sales_order（P2.4 最小 5 列 → P3 完整交易字段）=====
            migrationBuilder.AddColumn<string>(
                name: "request_no", table: "sales_order", type: "TEXT", maxLength: 64, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "member_name", table: "sales_order", type: "TEXT", maxLength: 24, nullable: false, defaultValue: "零售");
            migrationBuilder.AddColumn<long>(
                name: "vip", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(
                name: "contact", table: "sales_order", type: "TEXT", maxLength: 24, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "province", table: "sales_order", type: "TEXT", maxLength: 24, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "city", table: "sales_order", type: "TEXT", maxLength: 24, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "district", table: "sales_order", type: "TEXT", maxLength: 24, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "address", table: "sales_order", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<long>(
                name: "cost_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "total_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "pay_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "coupon_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "final_sales_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "use_voucher_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "manual_discount_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "retail_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "member_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "privilege_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "actual_coupon_deduct", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "waived_coupon_amount", table: "sales_order", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(
                name: "remark", table: "sales_order", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "refund_reason", table: "sales_order", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<DateTime>(
                name: "payment_time", table: "sales_order", type: "TEXT", nullable: false, defaultValue: DefaultTime);
            migrationBuilder.AddColumn<DateTime>(
                name: "completion_time", table: "sales_order", type: "TEXT", nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "create_by", table: "sales_order", type: "TEXT", maxLength: 32, nullable: true);
            migrationBuilder.AddColumn<DateTime>(
                name: "update_time", table: "sales_order", type: "TEXT", nullable: true);

            migrationBuilder.CreateIndex(
                name: "uk_sales_order_request_no", table: "sales_order", column: "request_no", unique: true);
            migrationBuilder.CreateIndex(
                name: "ix_sales_order_payment_time", table: "sales_order", column: "payment_time");

            // ===== 扩展 sales_order_item（P2.4 最小 6 列 → P3 完整明细）=====
            migrationBuilder.AddColumn<string>(
                name: "status", table: "sales_order_item", type: "TEXT", maxLength: 32, nullable: true);
            migrationBuilder.AddColumn<long>(
                name: "brand_id", table: "sales_order_item", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "goods_barcode", table: "sales_order_item", type: "TEXT", maxLength: 32, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(
                name: "goods_price", table: "sales_order_item", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "sale_price", table: "sales_order_item", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "purchase_price", table: "sales_order_item", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "vip_price", table: "sales_order_item", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "coupon", table: "sales_order_item", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(
                name: "category_id", table: "sales_order_item", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "category_name", table: "sales_order_item", type: "TEXT", maxLength: 128, nullable: true);

            // ===== 新建 sales_order_pay（组合支付明细，D-01 找零分摊）=====
            migrationBuilder.CreateTable(
                name: "sales_order_pay",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    pay_method_code = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    pay_method_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    pay_tag = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    original_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    net_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    change_allocated = table.Column<long>(type: "INTEGER", nullable: false),
                    pay_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sales_order_pay", x => x.id);
                    table.CheckConstraint("ck_sales_order_pay_nonneg", "original_amount >= 0 AND net_amount >= 0 AND change_allocated >= 0");
                });
            migrationBuilder.CreateIndex(
                name: "ix_sales_order_pay_order_no", table: "sales_order_pay", column: "order_no");

            // ===== 新建 order_log（订单操作日志）=====
            migrationBuilder.CreateTable(
                name: "order_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    order_id = table.Column<long>(type: "INTEGER", nullable: false),
                    description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    create_by = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_log", x => x.id);
                });
            migrationBuilder.CreateIndex(
                name: "ix_order_log_order_id", table: "order_log", column: "order_id");

            // ===== 新建 refund_idempotent（退款防重幂等，单店去租户）=====
            migrationBuilder.CreateTable(
                name: "refund_idempotent",
                columns: table => new
                {
                    req_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    biz_type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refund_idempotent", x => new { x.req_id, x.biz_type });
                });

            // ===== 新建 document_sequence（交易单据日序列）=====
            migrationBuilder.CreateTable(
                name: "document_sequence",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    document_prefix = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    business_date = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    sequence_value = table.Column<int>(type: "INTEGER", nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_sequence", x => x.id);
                    table.CheckConstraint("ck_document_sequence_value", "sequence_value >= 1 AND sequence_value <= 9999");
                });
            migrationBuilder.CreateIndex(
                name: "uk_document_sequence", table: "document_sequence",
                columns: new[] { "document_prefix", "business_date" }, unique: true);

            // ===== 新建 member_transaction（会员资金流水）=====
            migrationBuilder.CreateTable(
                name: "member_transaction",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    balance_after = table.Column<long>(type: "INTEGER", nullable: false),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_transaction", x => x.id);
                });
            migrationBuilder.CreateIndex(
                name: "ix_member_transaction_member", table: "member_transaction", column: "member_id");
            migrationBuilder.CreateIndex(
                name: "ix_member_transaction_time", table: "member_transaction", column: "create_time");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "member_transaction");
            migrationBuilder.DropTable(name: "document_sequence");
            migrationBuilder.DropTable(name: "refund_idempotent");
            migrationBuilder.DropTable(name: "order_log");
            migrationBuilder.DropTable(name: "sales_order_pay");

            migrationBuilder.DropColumn(name: "category_name", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "category_id", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "coupon", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "vip_price", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "purchase_price", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "sale_price", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "goods_price", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "goods_barcode", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "brand_id", table: "sales_order_item");
            migrationBuilder.DropColumn(name: "status", table: "sales_order_item");

            migrationBuilder.DropColumn(name: "update_time", table: "sales_order");
            migrationBuilder.DropColumn(name: "create_by", table: "sales_order");
            migrationBuilder.DropColumn(name: "completion_time", table: "sales_order");
            migrationBuilder.DropColumn(name: "payment_time", table: "sales_order");
            migrationBuilder.DropColumn(name: "refund_reason", table: "sales_order");
            migrationBuilder.DropColumn(name: "remark", table: "sales_order");
            migrationBuilder.DropColumn(name: "waived_coupon_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "actual_coupon_deduct", table: "sales_order");
            migrationBuilder.DropColumn(name: "privilege_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "member_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "retail_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "manual_discount_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "use_voucher_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "final_sales_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "coupon_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "pay_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "total_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "cost_amount", table: "sales_order");
            migrationBuilder.DropColumn(name: "address", table: "sales_order");
            migrationBuilder.DropColumn(name: "district", table: "sales_order");
            migrationBuilder.DropColumn(name: "city", table: "sales_order");
            migrationBuilder.DropColumn(name: "province", table: "sales_order");
            migrationBuilder.DropColumn(name: "contact", table: "sales_order");
            migrationBuilder.DropColumn(name: "vip", table: "sales_order");
            migrationBuilder.DropColumn(name: "member_name", table: "sales_order");
            migrationBuilder.DropColumn(name: "request_no", table: "sales_order");
        }
    }
}
