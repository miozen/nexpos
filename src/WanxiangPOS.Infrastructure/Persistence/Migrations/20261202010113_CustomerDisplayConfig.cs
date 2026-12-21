using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WanxiangPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// P3 客显副屏配置（D-027 #6）：新增 customer_display_config 单店配置表，
    /// 1:1 复刻旧版 SYSTEM_SETTING/customer_display 四项 welcomeText/promoThreshold/promoTemplate/paymentCodes。
    /// 主键固定 1，不覆盖既有配置与业务数据。
    /// </summary>
    public partial class CustomerDisplayConfig : Migration
    {
        private static readonly DateTime DefaultTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customer_display_config",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false),
                    welcome_text = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: "欢迎光临"),
                    promo_threshold = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: "满额立减，详情请咨询收银员"),
                    promo_template = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false, defaultValue: "欢迎光临|诚信经营|祝愿您购物愉快"),
                    payment_codes = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: "CASH,BALANCE,AGGREGATE"),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false, defaultValue: DefaultTime)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_display_config", x => x.id);
                });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "customer_display_config");
        }
    }
}
