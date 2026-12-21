using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P23InventoryStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "inventory_doc",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    doc_no = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    doc_type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    total_qty = table.Column<int>(type: "INTEGER", nullable: false),
                    total_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    @operator = table.Column<string>(name: "operator", type: "TEXT", maxLength: 64, nullable: true),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_doc", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inventory_doc_item",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    doc_no = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    barcode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    change_qty = table.Column<int>(type: "INTEGER", nullable: false),
                    cost_price = table.Column<long>(type: "INTEGER", nullable: false),
                    pre_stock = table.Column<long>(type: "INTEGER", nullable: false),
                    after_stock = table.Column<long>(type: "INTEGER", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_doc_item", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stock_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    goods_name = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    goods_barcode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    type = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    after_quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    order_no = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    remark = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    creator = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    cost_price_snapshot = table.Column<long>(type: "INTEGER", nullable: false),
                    impact_amount = table.Column<long>(type: "INTEGER", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_log", x => x.id);
                    table.CheckConstraint("ck_stock_log_type_nonempty", "length(type) > 0");
                });

            migrationBuilder.CreateIndex(
                name: "uk_inventory_doc_no",
                table: "inventory_doc",
                column: "doc_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_doc_item_doc_no",
                table: "inventory_doc_item",
                column: "doc_no");

            migrationBuilder.CreateIndex(
                name: "ix_stock_log_created_at",
                table: "stock_log",
                column: "created_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_stock_log_goods",
                table: "stock_log",
                column: "goods_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_log_order_no",
                table: "stock_log",
                column: "order_no");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_doc");

            migrationBuilder.DropTable(
                name: "inventory_doc_item");

            migrationBuilder.DropTable(
                name: "stock_log");
        }
    }
}
