using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D-046 Cloudflare R2 / S3 兼容加密全库云备份：新增 cloud_backup_config 配置表。
    /// </summary>
    public partial class CloudBackupConfig : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cloud_backup_config",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    enabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    endpoint = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    bucket_name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    key_prefix = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    access_key_id = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    secret_access_key = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    encryption_passphrase = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    retention_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 30),
                    last_success_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_uploaded_file_name = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    last_error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cloud_backup_config", x => x.id);
                });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "cloud_backup_config");
        }
    }
}
