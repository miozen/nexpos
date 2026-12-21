using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P23TurnoverSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "turnover_warning_snapshot",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    snapshot_date = table.Column<DateTime>(type: "TEXT", nullable: false),
                    replenish_count = table.Column<int>(type: "INTEGER", nullable: false),
                    dead_stock_count = table.Column<int>(type: "INTEGER", nullable: false),
                    top_replenish_goods = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    top_dead_stock_goods = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_turnover_warning_snapshot", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "uk_turnover_warning_snapshot_date",
                table: "turnover_warning_snapshot",
                column: "snapshot_date",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "turnover_warning_snapshot");
        }
    }
}
