using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// print_config 新增 feed_lines 列，支持后台配置切纸前走纸行数（默认 4 行）。
    /// </summary>
    public partial class PrintConfigFeedLines : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "feed_lines",
                table: "print_config",
                type: "INTEGER",
                nullable: false,
                defaultValue: 4);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "feed_lines",
                table: "print_config");
        }
    }
}
