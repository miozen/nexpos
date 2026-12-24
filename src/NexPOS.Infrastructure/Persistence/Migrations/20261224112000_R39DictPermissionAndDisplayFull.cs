using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.9 1:1 业务补齐迁移：
    /// 1. 新增 sys_dict、sys_dict_detail（支持运行期免改源码自由维护支付方式、支付子标签、会员类型等字典）；
    /// 2. 新增 sys_permission（树形资源权限管理：DIR/MENU/BUTTON）；
    /// 3. 扩展 customer_display_config（总开关、轮播间隔、海报素材库、待机轮播排期、收款码资产映射 JSON）。
    /// </summary>
    public partial class R39DictPermissionAndDisplayFull : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "enabled",
                table: "customer_display_config",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "interval_seconds",
                table: "customer_display_config",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<string>(
                name: "library_json",
                table: "customer_display_config",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "playlist_json",
                table: "customer_display_config",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "payment_qr_codes_json",
                table: "customer_display_config",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.CreateTable(
                name: "sys_dict",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    dict_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    dict_desc = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sys_dict", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sys_dict_detail",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    dict = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    value = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    cn_desc = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    en_desc = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    sort = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 999),
                    hidden = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sys_dict_detail", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sys_permission",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    permission_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    permission_type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    parent_id = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    icon = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    permission = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    router_path = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    component_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    component_path = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    sort = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 999),
                    hidden = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sys_permission", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "uk_sys_dict_name",
                table: "sys_dict",
                column: "dict_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sys_dict_detail_dict",
                table: "sys_dict_detail",
                column: "dict");

            migrationBuilder.CreateIndex(
                name: "ix_sys_permission_parent",
                table: "sys_permission",
                column: "parent_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "sys_permission");
            migrationBuilder.DropTable(name: "sys_dict_detail");
            migrationBuilder.DropTable(name: "sys_dict");

            migrationBuilder.DropColumn(name: "enabled", table: "customer_display_config");
            migrationBuilder.DropColumn(name: "interval_seconds", table: "customer_display_config");
            migrationBuilder.DropColumn(name: "library_json", table: "customer_display_config");
            migrationBuilder.DropColumn(name: "playlist_json", table: "customer_display_config");
            migrationBuilder.DropColumn(name: "payment_qr_codes_json", table: "customer_display_config");
        }
    }
}
