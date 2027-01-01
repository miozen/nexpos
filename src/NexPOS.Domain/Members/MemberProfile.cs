using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Members;

/// <summary>
/// 会员主档案（旧版 ums_member）。余额、券与消费金额均为正定点小数，持久化时 ×100。
/// 旧版没有独立停用状态位，删除是逻辑删除；详情/编辑按主键读取，不排除已删会员。
/// </summary>
public sealed class MemberProfile
{
    public long Id { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Type { get; private set; } = string.Empty;
    public string Phone { get; private set; } = string.Empty;
    public decimal Balance { get; private set; }
    public decimal Coupon { get; private set; }
    public string Province { get; private set; } = string.Empty;
    public string City { get; private set; } = string.Empty;
    public string District { get; private set; } = string.Empty;
    public string Address { get; private set; } = string.Empty;
    public decimal ConsumeAmount { get; private set; }
    public decimal ConsumeCoupon { get; private set; }
    public int ConsumeTimes { get; private set; }
    public int CancelTimes { get; private set; }
    public string Remark { get; private set; } = string.Empty;
    public bool Deleted { get; private set; }
    public string CreateBy { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public string UpdateBy { get; private set; } = string.Empty;
    public DateTime UpdateTime { get; private set; }
    public long? LegacyLevelId { get; private set; }
    public DateTime? LastVisitTime { get; private set; }
    public long? MergedToMemberId { get; private set; }
    public DateTime? MergedTime { get; private set; }

    private MemberProfile()
    {
    }

    public static MemberProfile Create(
        string code,
        string name,
        string type,
        string phone,
        string province,
        string city,
        string district,
        string address,
        decimal coupon,
        string remark,
        string operatorName,
        DateTime utcNow)
    {
        var member = new MemberProfile();
        ValidateProfile(name, type, phone, remark);
        var normalizedCoupon = PosMath.RoundHalfUp(coupon, PosMath.MoneyScale);
        if (normalizedCoupon < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员券额不能为负数。");
        }
        member.Code = Require(code, "卡号", 24);
        member.Name = name.Trim();
        member.Type = type.Trim();
        member.Phone = phone.Trim();
        member.Province = province ?? string.Empty;
        member.City = city ?? string.Empty;
        member.District = district ?? string.Empty;
        member.Address = address ?? string.Empty;
        member.Coupon = normalizedCoupon;
        member.Remark = remark ?? string.Empty;
        member.Balance = 0m;
        member.ConsumeAmount = 0m;
        member.ConsumeCoupon = 0m;
        member.ConsumeTimes = 0;
        member.CancelTimes = 0;
        member.Deleted = false;
        member.CreateBy = operatorName ?? string.Empty;
        member.UpdateBy = operatorName ?? string.Empty;
        member.CreateTime = utcNow;
        member.UpdateTime = utcNow;
        return member;
    }

    public static MemberProfile Restore(
        long id,
        string code,
        string name,
        string type,
        string phone,
        decimal balance,
        decimal coupon,
        string province,
        string city,
        string district,
        string address,
        decimal consumeAmount,
        decimal consumeCoupon,
        int consumeTimes,
        int cancelTimes,
        string remark,
        bool deleted,
        string createBy,
        DateTime createTime,
        string updateBy,
        DateTime updateTime,
        long? legacyLevelId,
        DateTime? lastVisitTime,
        long? mergedToMemberId,
        DateTime? mergedTime)
    {
        var member = Create(code, name, type, phone, province, city, district, address, coupon, remark, createBy, createTime);
        member.Id = id;
        member.Balance = balance;
        member.ConsumeAmount = consumeAmount;
        member.ConsumeCoupon = consumeCoupon;
        member.ConsumeTimes = consumeTimes;
        member.CancelTimes = cancelTimes;
        member.Deleted = deleted;
        member.UpdateBy = updateBy ?? string.Empty;
        member.UpdateTime = updateTime;
        member.LegacyLevelId = legacyLevelId;
        member.LastVisitTime = lastVisitTime;
        member.MergedToMemberId = mergedToMemberId;
        member.MergedTime = mergedTime;
        return member;
    }

    /// <summary>
    /// 编辑会员：旧版 DTO 不含 balance / 消费统计，但包含 coupon；这里按旧版语义写回 coupon。
    /// </summary>
    public void Update(
        string name,
        string type,
        string phone,
        string province,
        string city,
        string district,
        string address,
        decimal coupon,
        string remark,
        string operatorName,
        DateTime utcNow)
    {
        ValidateProfile(name, type, phone, remark);
        var normalizedCoupon = PosMath.RoundHalfUp(coupon, PosMath.MoneyScale);
        if (normalizedCoupon < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员券额不能为负数。");
        }
        Name = name.Trim();
        Type = type.Trim();
        Phone = phone.Trim();
        Province = province ?? string.Empty;
        City = city ?? string.Empty;
        District = district ?? string.Empty;
        Address = address ?? string.Empty;
        Coupon = normalizedCoupon;
        Remark = remark ?? string.Empty;
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    public void MarkDeleted(string operatorName, DateTime utcNow)
    {
        Deleted = true;
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    /// <summary>导入命中已有手机号：余额与券累加，并复活已删会员；旧版没有导入幂等键。</summary>
    public void ApplyImport(decimal balanceDelta, decimal couponDelta, string operatorName, DateTime utcNow)
    {
        Balance = PosMath.RoundHalfUp(Balance + balanceDelta, PosMath.MoneyScale);
        Coupon = PosMath.RoundHalfUp(Coupon + couponDelta, PosMath.MoneyScale);
        Deleted = false;
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    /// <summary>合并：目标会员接收来源余额与消费统计（L-13）。</summary>
    public void ReceiveMergedBalance(
        decimal transferred,
        string operatorName,
        DateTime utcNow,
        decimal consumeAmountDelta = 0m,
        decimal consumeCouponDelta = 0m,
        int consumeTimesDelta = 0,
        int cancelTimesDelta = 0)
    {
        Balance = PosMath.RoundHalfUp(Balance + transferred, PosMath.MoneyScale);
        if (consumeAmountDelta > 0m)
        {
            ConsumeAmount = PosMath.RoundHalfUp(ConsumeAmount + consumeAmountDelta, PosMath.MoneyScale);
        }
        if (consumeCouponDelta > 0m)
        {
            ConsumeCoupon = PosMath.RoundHalfUp(ConsumeCoupon + consumeCouponDelta, PosMath.MoneyScale);
        }
        if (consumeTimesDelta > 0)
        {
            ConsumeTimes += consumeTimesDelta;
        }
        if (cancelTimesDelta > 0)
        {
            CancelTimes += cancelTimesDelta;
        }
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    /// <summary>合并：来源会员余额清零，逻辑删除，并记录合并去向。</summary>
    public void MarkMerged(long targetId, DateTime utcNow)
    {
        Balance = 0m;
        Deleted = true;
        MergedToMemberId = targetId;
        MergedTime = utcNow;
        UpdateTime = utcNow;
    }

    public bool HasNonZeroBalanceOrCoupon() => Balance != 0m || Coupon != 0m;

    /// <summary>R3.6 / D-036：余额变动（支持正数充值与负数扣减，变动后余额不得小于 0）。</summary>
    public void ApplyBalanceDelta(decimal delta, string operatorName, DateTime utcNow)
    {
        var next = PosMath.RoundHalfUp(Balance + delta, PosMath.MoneyScale);
        if (next < 0m)
        {
            throw new BusinessException(BizErrorCode.InsufficientBalance, $"会员余额不足：当前 {Balance:0.00}，扣减 {Math.Abs(delta):0.00}。");
        }

        Balance = next;
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    /// <summary>R3.6 / D-036：会员券变动（支持正数充值/赠送与负数扣减，变动后券额不得小于 0）。</summary>
    public void ApplyCouponDelta(decimal delta, string operatorName, DateTime utcNow)
    {
        var next = PosMath.RoundHalfUp(Coupon + delta, PosMath.MoneyScale);
        if (next < 0m)
        {
            throw new BusinessException(BizErrorCode.CouponNotEnough, $"会员券不足：当前 {Coupon:0.00}，扣减 {Math.Abs(delta):0.00}。");
        }

        Coupon = next;
        UpdateBy = operatorName ?? string.Empty;
        UpdateTime = utcNow;
    }

    private static void ValidateProfile(string name, string type, string phone, string remark)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 24)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员名称不能为空且不得超过 24 个字符。");
        }

        if (string.IsNullOrWhiteSpace(type) || type.Trim().Length > 10)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员类型不能为空且不得超过 10 个字符。");
        }

        if (string.IsNullOrWhiteSpace(phone) || phone.Trim().Length > 24)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "手机号不能为空且不得超过 24 个字符。");
        }

        if ((remark ?? string.Empty).Length > 255)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "备注不得超过 255 个字符。");
        }
    }

    private static string Require(string value, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{label}不能为空且不得超过 {maxLength} 个字符。");
        }
        return value.Trim();
    }
}
