using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.5 P0：为 member_target_progress_log 补充 action 与 request_no 列及索引，
    /// 支撑混合收银台 TARGET 计划自动累计（SALE_CONTRIBUTION）、订单退款待复核审计（REFUND_REVIEW_REQUIRED）
    /// 与三类权益通用办理流水 1:1 对齐 V1.0.14。
    /// </summary>
    public partial class R35TargetProgressActionAndAudit : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "action",
                table: "member_target_progress_log",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "SALE_CONTRIBUTION");

            migrationBuilder.AddColumn<string>(
                name: "request_no",
                table: "member_target_progress_log",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_target_log_ref_order",
                table: "member_target_progress_log",
                column: "ref_order_no");

            migrationBuilder.CreateIndex(
                name: "ix_member_target_log_req_no",
                table: "member_target_progress_log",
                column: "request_no");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_member_target_log_req_no",
                table: "member_target_progress_log");

            migrationBuilder.DropIndex(
                name: "ix_member_target_log_ref_order",
                table: "member_target_progress_log");

            migrationBuilder.DropColumn(
                name: "request_no",
                table: "member_target_progress_log");

            migrationBuilder.DropColumn(
                name: "action",
                table: "member_target_progress_log");
        }
    }
}
