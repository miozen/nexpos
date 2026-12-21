using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P22GoodsCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "product_brand",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    name = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    logo = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_brand", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "product_category",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    parent_id = table.Column<long>(type: "INTEGER", nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    icon = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_category", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "product",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    brand_id = table.Column<long>(type: "INTEGER", nullable: true),
                    category_id = table.Column<long>(type: "INTEGER", nullable: true),
                    barcode = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    name = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    pinyin = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    pic = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    unit = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    size = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    description = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    purchase_price = table.Column<long>(type: "INTEGER", nullable: false),
                    sale_price = table.Column<long>(type: "INTEGER", nullable: false),
                    vip_price = table.Column<long>(type: "INTEGER", nullable: false),
                    coupon = table.Column<long>(type: "INTEGER", nullable: false),
                    stock = table.Column<long>(type: "INTEGER", nullable: false),
                    sales = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    is_discount_participable = table.Column<bool>(type: "INTEGER", nullable: false),
                    mnemonic_code = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    is_combo = table.Column<bool>(type: "INTEGER", nullable: false),
                    avg_cost_price = table.Column<long>(type: "INTEGER", nullable: false),
                    last_purchase_price = table.Column<long>(type: "INTEGER", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product", x => x.id);
                    table.CheckConstraint("ck_product_purchase_nonneg", "purchase_price >= 0");
                    table.CheckConstraint("ck_product_sale_nonneg", "sale_price >= 0");
                    table.CheckConstraint("ck_product_stock_nonneg", "stock >= 0");
                    table.ForeignKey(
                        name: "FK_product_product_brand_brand_id",
                        column: x => x.brand_id,
                        principalTable: "product_brand",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_product_product_category_category_id",
                        column: x => x.category_id,
                        principalTable: "product_category",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "product_combo",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    combo_goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    sub_goods_id = table.Column<long>(type: "INTEGER", nullable: false),
                    sub_goods_qty = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_combo", x => x.id);
                    table.ForeignKey(
                        name: "FK_product_combo_product_combo_goods_id",
                        column: x => x.combo_goods_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_product_combo_product_sub_goods_id",
                        column: x => x.sub_goods_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sku_level_price",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    sku_id = table.Column<long>(type: "INTEGER", nullable: false),
                    level_code = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    member_price = table.Column<long>(type: "INTEGER", nullable: false),
                    member_coupon = table.Column<long>(type: "INTEGER", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sku_level_price", x => x.id);
                    table.CheckConstraint("ck_sku_level_price_nonneg", "member_price >= 0 AND member_coupon >= 0");
                    table.ForeignKey(
                        name: "FK_sku_level_price_product_sku_id",
                        column: x => x.sku_id,
                        principalTable: "product",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_product_brand",
                table: "product",
                column: "brand_id");

            migrationBuilder.CreateIndex(
                name: "ix_product_category",
                table: "product",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "uk_product_barcode",
                table: "product",
                column: "barcode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uk_product_brand_name",
                table: "product_brand",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_product_category_parent",
                table: "product_category",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_product_combo_goods",
                table: "product_combo",
                column: "combo_goods_id");

            migrationBuilder.CreateIndex(
                name: "IX_product_combo_sub_goods_id",
                table: "product_combo",
                column: "sub_goods_id");

            migrationBuilder.CreateIndex(
                name: "uk_sku_level_price",
                table: "sku_level_price",
                columns: new[] { "sku_id", "level_code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "product_combo");

            migrationBuilder.DropTable(
                name: "sku_level_price");

            migrationBuilder.DropTable(
                name: "product");

            migrationBuilder.DropTable(
                name: "product_brand");

            migrationBuilder.DropTable(
                name: "product_category");
        }
    }
}
