using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Members;

/// <summary>
/// 会员余额/券/满减券变动流水（旧版 ums_member_log）。
/// 金额列持久化 ×100；姓名与手机号为变动时快照，不回查会员主档。
/// </summary>
public sealed class MemberLog
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string? MemberName { get; private set; }
    public string? MemberPhone { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string OperateType { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public decimal AfterAmount { get; private set; }
    public string? Remark { get; private set; }
    public string CreateBy { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public string? OrderNo { get; private set; }
    public decimal? RealAmount { get; private set; }

    private MemberLog()
    {
    }

    public static MemberLog Create(
        long memberId,
        string? memberName,
        string? memberPhone,
        string type,
        string operateType,
        decimal amount,
        decimal afterAmount,
        string? remark,
        string createBy,
        DateTime createTime,
        string? orderNo,
        decimal? realAmount)
    {
        if (memberId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员ID无效。");
        }

        if (string.IsNullOrWhiteSpace(type) || type.Trim().Length > 20)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "资产类型不能为空。");
        }

        if (string.IsNullOrWhiteSpace(operateType) || operateType.Trim().Length > 20)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "操作类型不能为空。");
        }

        return new MemberLog
        {
            MemberId = memberId,
            MemberName = Cut(memberName, 64),
            MemberPhone = Cut(memberPhone, 20),
            Type = type.Trim(),
            OperateType = operateType.Trim(),
            Amount = PosMath.RoundHalfUp(amount, PosMath.MoneyScale),
            AfterAmount = PosMath.RoundHalfUp(afterAmount, PosMath.MoneyScale),
            Remark = Cut(remark, 255),
            CreateBy = createBy ?? string.Empty,
            CreateTime = createTime,
            OrderNo = Cut(orderNo, 64),
            RealAmount = realAmount.HasValue ? PosMath.RoundHalfUp(realAmount.Value, PosMath.MoneyScale) : null
        };
    }

    public static MemberLog Restore(
        long id,
        long memberId,
        string? memberName,
        string? memberPhone,
        string type,
        string operateType,
        decimal amount,
        decimal afterAmount,
        string? remark,
        string createBy,
        DateTime createTime,
        string? orderNo,
        decimal? realAmount)
    {
        var log = Create(memberId, memberName, memberPhone, type, operateType, amount, afterAmount, remark, createBy, createTime, orderNo, realAmount);
        log.Id = id;
        return log;
    }

    private static string? Cut(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
