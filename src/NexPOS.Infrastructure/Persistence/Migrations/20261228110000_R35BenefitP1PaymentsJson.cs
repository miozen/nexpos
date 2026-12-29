using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// R3.5 P1：为 member_amount_right 与 member_amount_pickup 增加 payments_json 列，
    /// 持久化组合支付方式与支付渠道明细（paySubTag），供权益凭证与提货单 1:1 完整展示。
    /// </summary>
    public partial class R35BenefitP1PaymentsJson : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "payments_json",
                table: "member_amount_right",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payments_json",
                table: "member_amount_pickup",
                type: "TEXT",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "payments_json",
                table: "member_amount_pickup");

            migrationBuilder.DropColumn(
                name: "payments_json",
                table: "member_amount_right");
        }
    }
}
