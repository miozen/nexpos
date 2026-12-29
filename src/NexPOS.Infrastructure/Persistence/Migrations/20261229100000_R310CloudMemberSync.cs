using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.10 NexPos云同步：新增 cloud_member_sync_outbox、cloud_member_sync_bootstrap、cloud_member_sync_config 三张表。
    /// 单店去租户（D-013 / D-039），保留 store_id（默认 store-01）用于云端 D1 分区。
    /// </summary>
    public partial class R310CloudMemberSync : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cloud_member_sync_outbox",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<long>(type: "INTEGER", nullable: false),
                    operation = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    snapshot_version = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false, defaultValue: "PENDING"),
                    retry_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    next_retry_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    processing_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    sent_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    create_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cloud_member_sync_outbox", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cloud_member_sync_bootstrap",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false, defaultValue: "PENDING"),
                    cursor_member_id = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    total_enqueued = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    started_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    completed_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cloud_member_sync_bootstrap", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cloud_member_sync_config",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    endpoint = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    store_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: "store-01"),
                    signing_secret_base64 = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    search_hmac_secret_base64 = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    initial_backfill_batch_size = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 500),
                    update_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cloud_member_sync_config", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "uk_cloud_member_sync_outbox_member",
                table: "cloud_member_sync_outbox",
                column: "member_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_cloud_member_sync_outbox_dispatch",
                table: "cloud_member_sync_outbox",
                columns: new[] { "status", "next_retry_at", "id" });

            migrationBuilder.CreateIndex(
                name: "idx_cloud_member_sync_outbox_processing",
                table: "cloud_member_sync_outbox",
                columns: new[] { "status", "processing_at" });

            migrationBuilder.CreateIndex(
                name: "idx_cloud_member_sync_bootstrap_status",
                table: "cloud_member_sync_bootstrap",
                column: "status");

            migrationBuilder.Sql(
                "UPDATE sys_permission SET permission_name = 'NexPos云同步' WHERE router_path = 'sys-cloud' AND permission_name = '云端同步配置';");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "cloud_member_sync_config");
            migrationBuilder.DropTable(name: "cloud_member_sync_bootstrap");
            migrationBuilder.DropTable(name: "cloud_member_sync_outbox");
        }
    }
}
