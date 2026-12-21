using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261201111500_P24MemberProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "member_amount_right",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_amount_right", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_brand_level",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    brand = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    level_code = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_brand_level", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_coupon",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    rule_id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    get_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_coupon", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    member_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    member_phone = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    operate_type = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    after_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_by = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    real_amount = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_merge",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    merge_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    target_member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    reason = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    source_balance_before = table.Column<long>(type: "INTEGER", nullable: false),
                    target_balance_before = table.Column<long>(type: "INTEGER", nullable: false),
                    transferred_balance = table.Column<long>(type: "INTEGER", nullable: false),
                    transferred_unused_coupon_count = table.Column<int>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    complete_time = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_merge", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_profile",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    code = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    phone = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    balance = table.Column<long>(type: "INTEGER", nullable: false),
                    coupon = table.Column<long>(type: "INTEGER", nullable: false),
                    province = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    city = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    district = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    address = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    consume_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    consume_coupon = table.Column<long>(type: "INTEGER", nullable: false),
                    consume_times = table.Column<int>(type: "INTEGER", nullable: false),
                    cancel_times = table.Column<int>(type: "INTEGER", nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    deleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    create_by = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_by = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    legacy_level_id = table.Column<long>(type: "INTEGER", nullable: true),
                    last_visit_time = table.Column<DateTime>(type: "TEXT", nullable: true),
                    merged_to_member_id = table.Column<long>(type: "INTEGER", nullable: true),
                    merged_time = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_profile", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_quantity_right",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_quantity_right", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "member_target_plan",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_target_plan", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "recharge_order",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    gift_coupon = table.Column<long>(type: "INTEGER", nullable: false),
                    real_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recharge_order", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sales_order",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sales_order", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sales_order_item",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_name = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    return_quantity = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sales_order_item", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_member_amount_right_member",
                table: "member_amount_right",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "uk_member_brand_level",
                table: "member_brand_level",
                columns: new[] { "member_id", "brand" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_coupon_member",
                table: "member_coupon",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "ix_member_log_member",
                table: "member_log",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "ix_member_log_type_time",
                table: "member_log",
                columns: new[] { "member_id", "type", "create_time" });

            migrationBuilder.CreateIndex(
                name: "ix_member_merge_target_time",
                table: "member_merge",
                columns: new[] { "target_member_id", "create_time" });

            migrationBuilder.CreateIndex(
                name: "uk_member_merge_no",
                table: "member_merge",
                column: "merge_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uk_member_merge_source",
                table: "member_merge",
                column: "source_member_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_profile_code",
                table: "member_profile",
                column: "code");

            migrationBuilder.CreateIndex(
                name: "ix_member_profile_phone",
                table: "member_profile",
                column: "phone");

            migrationBuilder.CreateIndex(
                name: "ix_member_profile_update_time",
                table: "member_profile",
                column: "update_time");

            migrationBuilder.CreateIndex(
                name: "ix_member_quantity_right_member",
                table: "member_quantity_right",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "ix_member_target_plan_member",
                table: "member_target_plan",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "ix_recharge_order_member",
                table: "recharge_order",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "uk_recharge_order_no",
                table: "recharge_order",
                column: "order_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_member",
                table: "sales_order",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "uk_sales_order_no",
                table: "sales_order",
                column: "order_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_item_no",
                table: "sales_order_item",
                column: "order_no");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "member_amount_right");

            migrationBuilder.DropTable(
                name: "member_brand_level");

            migrationBuilder.DropTable(
                name: "member_coupon");

            migrationBuilder.DropTable(
                name: "member_log");

            migrationBuilder.DropTable(
                name: "member_merge");

            migrationBuilder.DropTable(
                name: "member_profile");

            migrationBuilder.DropTable(
                name: "member_quantity_right");

            migrationBuilder.DropTable(
                name: "member_target_plan");

            migrationBuilder.DropTable(
                name: "recharge_order");

            migrationBuilder.DropTable(
                name: "sales_order");

            migrationBuilder.DropTable(
                name: "sales_order_item");
        }
    }
}
