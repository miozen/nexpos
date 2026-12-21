using NexPOS.Domain.Members;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class P24MemberDomainRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_ForcesBalanceZero_ButKeepsLegacyCouponValue()
    {
        var member = MemberProfile.Create(
            "00000001", "张三", "MEMBER", "13800138000", "", "", "", "",
            coupon: 88.88m, "老客户", "admin", Now);

        Assert.Equal(0m, member.Balance);
        Assert.Equal(88.88m, member.Coupon);
        Assert.Equal("MEMBER", member.Type);
        Assert.False(member.Deleted);
    }

    [Fact]
    public void Update_WritesCouponBack_AsLegacyServiceDoes()
    {
        var member = MemberProfile.Create(
            "00000002", "李四", "MEMBER", "13900139000", "", "", "", "",
            50m, "", "admin", Now);

        member.Update("李四", "MEMBER", "13900139000", "", "", "", "", 0m, "普通编辑", "admin", Now.AddMinutes(1));

        Assert.Equal(0m, member.Coupon);
        Assert.Equal("普通编辑", member.Remark);
    }

    [Fact]
    public void ApplyImport_AccumulatesAssets_AndRevivesDeletedMember()
    {
        var member = MemberProfile.Create(
            "00000003", "王五", "MEMBER", "13700137000", "", "", "", "",
            0m, "", "admin", Now);
        member.ApplyImport(10m, 2m, "admin", Now);
        member.MarkDeleted("admin", Now.AddMinutes(1));

        member.ApplyImport(5m, 1m, "admin", Now.AddMinutes(2));

        Assert.Equal(15m, member.Balance);
        Assert.Equal(3m, member.Coupon);
        Assert.False(member.Deleted);
    }

    [Fact]
    public void MarkMerged_ClearsBalance_AndMarksLogicalDelete()
    {
        var member = MemberProfile.Create(
            "00000004", "来源会员", "MEMBER", "13600136000", "", "", "", "",
            0m, "", "admin", Now);
        member.ApplyImport(123.45m, 0m, "admin", Now);

        member.MarkMerged(99L, Now.AddMinutes(1));

        Assert.Equal(0m, member.Balance);
        Assert.True(member.Deleted);
        Assert.Equal(99L, member.MergedToMemberId);
        Assert.NotNull(member.MergedTime);
    }

    [Fact]
    public void DeleteGuard_UsesNonZeroCheck_NotPositiveOnly()
    {
        var member = MemberProfile.Create(
            "00000005", "负余额会员", "MEMBER", "13500135000", "", "", "", "",
            0m, "", "admin", Now);
        member.ApplyImport(-1m, 0m, "admin", Now);

        Assert.True(member.HasNonZeroBalanceOrCoupon());
    }

    [Fact]
    public void Merge_StatusAndReplayOnlyValidateDirection()
    {
        var merge = MemberMerge.Create(
            "MERGE-REPLAY-1", 10L, 20L, "重复档案合并", 12.34m, 0m, 2, "admin", Now);

        Assert.Equal(MemberMerge.StatusPending, merge.Status);
        Assert.True(merge.MatchesDirection(10L, 20L));
        Assert.False(merge.MatchesDirection(20L, 10L));

        merge.Complete(Now.AddMinutes(1));
        Assert.Equal(MemberMerge.StatusCompleted, merge.Status);
        Assert.Equal(Now.AddMinutes(1), merge.CompleteTime);
        Assert.True(merge.MatchesDirection(10L, 20L));
    }

    [Fact]
    public void MemberLog_KeepsNamePhoneSnapshot_AndRoundsHalfUp()
    {
        var log = MemberLog.Create(
            1L, "快照姓名", "13800138000", "BALANCE", "IMPORT", 1.005m, 1.005m,
            "导入", "admin", Now, "SYS_IMPORT", 1.005m);

        Assert.Equal("快照姓名", log.MemberName);
        Assert.Equal("13800138000", log.MemberPhone);
        Assert.Equal(1.01m, log.Amount);
        Assert.Equal(1.01m, log.AfterAmount);
        Assert.Equal(1.01m, log.RealAmount);
    }
}
