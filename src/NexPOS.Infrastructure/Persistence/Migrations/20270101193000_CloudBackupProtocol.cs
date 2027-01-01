using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D-046 补充：cloud_backup_config 新增 protocol 列，支持 WebDAV（默认）与 S3 / R2 双协议。
    /// </summary>
    public partial class CloudBackupProtocol : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "protocol",
                table: "cloud_backup_config",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "WEBDAV");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "protocol",
                table: "cloud_backup_config");
        }
    }
}
