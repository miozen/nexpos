using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations;

public partial class InitialCreate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "store_profile",
            columns: table => new
            {
                id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                store_code = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                store_name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                cash_float_amount = table.Column<long>(type: "INTEGER", nullable: false),
                default_low_stock_threshold = table.Column<long>(type: "INTEGER", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_store_profile", x => x.id);
                table.CheckConstraint("ck_store_profile_cash_nonneg", "cash_float_amount >= 0");
                table.CheckConstraint("ck_store_profile_threshold_nonneg", "default_low_stock_threshold >= 0");
            });

        migrationBuilder.CreateIndex(
            name: "uk_store_profile_code",
            table: "store_profile",
            column: "store_code",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "store_profile");
    }
}
