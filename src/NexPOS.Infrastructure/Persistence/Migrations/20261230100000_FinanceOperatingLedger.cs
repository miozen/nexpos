using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// FM-06 轻量化经营收支管理：新增 operating_category、operating_entry 两张表。
    /// </summary>
    public partial class FinanceOperatingLedger : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operating_category",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    direction = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    is_system = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    is_fixed_monthly = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    sort = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operating_category", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "operating_entry",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    business_date = table.Column<DateTime>(type: "TEXT", nullable: false),
                    direction = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    category_id = table.Column<long>(type: "INTEGER", nullable: false),
                    category_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    amount = table.Column<long>(type: "INTEGER", nullable: false),
                    pay_method = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    summary = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    remark = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    operator_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operating_entry", x => x.id);
                    table.CheckConstraint("ck_operating_entry_amount_pos", "amount > 0");
                });

            migrationBuilder.CreateIndex(
                name: "uk_operating_category_dir_name",
                table: "operating_category",
                columns: new[] { "direction", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_operating_entry_date_dir",
                table: "operating_entry",
                columns: new[] { "business_date", "direction" });

            migrationBuilder.CreateIndex(
                name: "idx_operating_entry_category",
                table: "operating_entry",
                column: "category_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "operating_entry");
            migrationBuilder.DropTable(name: "operating_category");
        }
    }
}
