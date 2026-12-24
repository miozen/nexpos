using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.9 经营策略 1:1 补齐旧版 sys_strategy 7 项决策看板核心算法参数。
    /// 定点整型列与既有 moneyConverter (scale=2) 保持一致：1.0 -> 100，50.0 -> 5000。
    /// </summary>
    public partial class R39BusinessStrategyAlgorithmParams : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "traffic_order_threshold",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 100L);

            migrationBuilder.AddColumn<long>(
                name: "traffic_value_threshold",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5000L);

            migrationBuilder.AddColumn<int>(
                name: "turnover_lead_time",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<int>(
                name: "turnover_target_days",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 14);

            migrationBuilder.AddColumn<int>(
                name: "dead_stock_days",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "weekly_analysis_days",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 180);

            migrationBuilder.AddColumn<int>(
                name: "monthly_analysis_days",
                table: "business_strategy",
                type: "INTEGER",
                nullable: false,
                defaultValue: 365);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "traffic_order_threshold", table: "business_strategy");
            migrationBuilder.DropColumn(name: "traffic_value_threshold", table: "business_strategy");
            migrationBuilder.DropColumn(name: "turnover_lead_time", table: "business_strategy");
            migrationBuilder.DropColumn(name: "turnover_target_days", table: "business_strategy");
            migrationBuilder.DropColumn(name: "dead_stock_days", table: "business_strategy");
            migrationBuilder.DropColumn(name: "weekly_analysis_days", table: "business_strategy");
            migrationBuilder.DropColumn(name: "monthly_analysis_days", table: "business_strategy");
        }
    }
}
