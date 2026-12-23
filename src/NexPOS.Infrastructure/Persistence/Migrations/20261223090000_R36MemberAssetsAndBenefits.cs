using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.6 会员资产（充值/负数扣减/D-05 精准红冲）与复杂权益（QUANTITY / AMOUNT / TARGET）增量迁移。
    /// 保留已有表名与数据，扩展 member_coupon / member_quantity_right / member_amount_right / member_target_plan
    /// 并新增 coupon_rule / brand_benefit_tier / brand_amount_package 及提货/进度流水表。
    /// </summary>
    public partial class R36MemberAssetsAndBenefits : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. D-05: member_coupon 增加来源充值单号
            migrationBuilder.AddColumn<string>(
                name: "source_order_no",
                table: "member_coupon",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_coupon_source_order_no",
                table: "member_coupon",
                column: "source_order_no");

            // 2. 扩展 member_quantity_right
            migrationBuilder.AddColumn<long>(name: "brand_id", table: "member_quantity_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "tier_id", table: "member_quantity_right", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(name: "tier_name", table: "member_quantity_right", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(name: "goods_id", table: "member_quantity_right", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(name: "goods_name", table: "member_quantity_right", type: "TEXT", maxLength: 128, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(name: "total_qty", table: "member_quantity_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "remaining_qty", table: "member_quantity_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "sale_price", table: "member_quantity_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "pay_amount", table: "member_quantity_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(name: "request_no", table: "member_quantity_right", type: "TEXT", maxLength: 64, nullable: true);
            migrationBuilder.AddColumn<string>(name: "remark", table: "member_quantity_right", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<string>(name: "operator_name", table: "member_quantity_right", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<DateTime>(name: "create_time", table: "member_quantity_right", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            migrationBuilder.AddColumn<DateTime>(name: "update_time", table: "member_quantity_right", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            migrationBuilder.CreateIndex(
                name: "uk_member_qty_right_request_no",
                table: "member_quantity_right",
                column: "request_no",
                unique: true);

            // 3. 扩展 member_amount_right
            migrationBuilder.AddColumn<long>(name: "brand_id", table: "member_amount_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "package_id", table: "member_amount_right", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(name: "package_name", table: "member_amount_right", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(name: "total_amount", table: "member_amount_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "remaining_amount", table: "member_amount_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "sale_price", table: "member_amount_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "pay_amount", table: "member_amount_right", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(name: "request_no", table: "member_amount_right", type: "TEXT", maxLength: 64, nullable: true);
            migrationBuilder.AddColumn<string>(name: "remark", table: "member_amount_right", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<string>(name: "operator_name", table: "member_amount_right", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<DateTime>(name: "create_time", table: "member_amount_right", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            migrationBuilder.AddColumn<DateTime>(name: "update_time", table: "member_amount_right", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            migrationBuilder.CreateIndex(
                name: "uk_member_amt_right_request_no",
                table: "member_amount_right",
                column: "request_no",
                unique: true);

            // 4. 扩展 member_target_plan
            migrationBuilder.AddColumn<long>(name: "brand_id", table: "member_target_plan", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "tier_id", table: "member_target_plan", type: "INTEGER", nullable: true);
            migrationBuilder.AddColumn<string>(name: "plan_name", table: "member_target_plan", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(name: "target_amount", table: "member_target_plan", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "current_amount", table: "member_target_plan", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(name: "upgrade_level_code", table: "member_target_plan", type: "TEXT", maxLength: 32, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "remark", table: "member_target_plan", type: "TEXT", maxLength: 255, nullable: true);
            migrationBuilder.AddColumn<string>(name: "operator_name", table: "member_target_plan", type: "TEXT", maxLength: 64, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<DateTime>(name: "achieved_time", table: "member_target_plan", type: "TEXT", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "create_time", table: "member_target_plan", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            migrationBuilder.AddColumn<DateTime>(name: "update_time", table: "member_target_plan", type: "TEXT", nullable: false, defaultValue: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            // 5. 新增表：coupon_rule
            migrationBuilder.CreateTable(
                name: "coupon_rule",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    threshold_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    discount_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    valid_days = table.Column<int>(type: "INTEGER", nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_coupon_rule", x => x.id));

            // 6. 新增表：brand_benefit_tier
            migrationBuilder.CreateTable(
                name: "brand_benefit_tier",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    brand_id = table.Column<long>(type: "INTEGER", nullable: false),
                    benefit_type = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    target_quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    target_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    sale_price = table.Column<long>(type: "INTEGER", nullable: false),
                    upgrade_level_code = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_brand_benefit_tier", x => x.id));

            migrationBuilder.CreateIndex(name: "ix_brand_benefit_tier_brand", table: "brand_benefit_tier", column: "brand_id");

            // 7. 新增表：brand_amount_package
            migrationBuilder.CreateTable(
                name: "brand_amount_package",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    brand_id = table.Column<long>(type: "INTEGER", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    face_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    sale_price = table.Column<long>(type: "INTEGER", nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    sort_order = table.Column<int>(type: "INTEGER", nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_brand_amount_package", x => x.id));

            migrationBuilder.CreateIndex(name: "ix_brand_amount_package_brand", table: "brand_amount_package", column: "brand_id");

            // 8. 数量权益流水与提货单
            migrationBuilder.CreateTable(
                name: "member_quantity_right_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    right_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    operate_type = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    delta_qty = table.Column<long>(type: "INTEGER", nullable: false),
                    after_qty = table.Column<long>(type: "INTEGER", nullable: false),
                    ref_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_member_quantity_right_log", x => x.id));

            migrationBuilder.CreateIndex(name: "ix_member_qty_right_log_right", table: "member_quantity_right_log", column: "right_id");

            migrationBuilder.CreateTable(
                name: "member_quantity_pickup",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    pickup_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    right_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    goods_barcode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    returned_quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_member_quantity_pickup", x => x.id));

            migrationBuilder.CreateIndex(name: "uk_member_qty_pickup_no", table: "member_quantity_pickup", column: "pickup_no", unique: true);
            migrationBuilder.CreateIndex(name: "ix_member_qty_pickup_right", table: "member_quantity_pickup", column: "right_id");

            // 9. 金额权益流水与提货单
            migrationBuilder.CreateTable(
                name: "member_amount_right_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    right_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    operate_type = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    delta_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    after_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    ref_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_member_amount_right_log", x => x.id));

            migrationBuilder.CreateIndex(name: "ix_member_amt_right_log_right", table: "member_amount_right_log", column: "right_id");

            migrationBuilder.CreateTable(
                name: "member_amount_pickup",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    pickup_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    right_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    goods_barcode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    deducted_right_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    makeup_pay_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    makeup_pay_method = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_member_amount_pickup", x => x.id));

            migrationBuilder.CreateIndex(name: "uk_member_amt_pickup_no", table: "member_amount_pickup", column: "pickup_no", unique: true);
            migrationBuilder.CreateIndex(name: "ix_member_amt_pickup_right", table: "member_amount_pickup", column: "right_id");

            // 10. 升级计划进度流水
            migrationBuilder.CreateTable(
                name: "member_target_progress_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    plan_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    delta_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    after_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    ref_order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_member_target_progress_log", x => x.id));

            migrationBuilder.CreateIndex(name: "ix_member_target_log_plan", table: "member_target_progress_log", column: "plan_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "member_target_progress_log");
            migrationBuilder.DropTable(name: "member_amount_pickup");
            migrationBuilder.DropTable(name: "member_amount_right_log");
            migrationBuilder.DropTable(name: "member_quantity_pickup");
            migrationBuilder.DropTable(name: "member_quantity_right_log");
            migrationBuilder.DropTable(name: "brand_amount_package");
            migrationBuilder.DropTable(name: "brand_benefit_tier");
            migrationBuilder.DropTable(name: "coupon_rule");
            migrationBuilder.DropIndex(name: "ix_member_coupon_source_order_no", table: "member_coupon");
            migrationBuilder.DropColumn(name: "source_order_no", table: "member_coupon");
        }
    }
}
