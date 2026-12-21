using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WanxiangPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// P3 会员满减券核销与整单退款原路还原所需字段：
    /// 为 member_coupon 增加 order_no / use_time 及索引 ix_member_coupon_order_no，
    /// 对齐旧版 pos_member_coupon.order_no 与 use_time 语义。
    /// </summary>
    public partial class P3MemberCouponOrderRef : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "order_no",
                table: "member_coupon",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "use_time",
                table: "member_coupon",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_member_coupon_order_no",
                table: "member_coupon",
                column: "order_no");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_member_coupon_order_no",
                table: "member_coupon");

            migrationBuilder.DropColumn(
                name: "use_time",
                table: "member_coupon");

            migrationBuilder.DropColumn(
                name: "order_no",
                table: "member_coupon");
        }
    }
}
