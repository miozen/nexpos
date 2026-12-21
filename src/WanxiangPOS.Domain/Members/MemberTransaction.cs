using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Domain.Members;

/// <summary>
/// 会员资金流水（对应旧版 gms_member_transaction，D-027 #7 纳入 P3）。
/// 收银写 CONSUME、退款写 REFUND；充值红冲等 RECHARGE/IMPORT 类型保留供 P4 复用。
/// </summary>
public sealed class MemberTransaction
{
    public const string TypeRecharge = "RECHARGE";
    public const string TypeConsume = "CONSUME";
    public const string TypeRefund = "REFUND";
    public const string TypeImport = "IMPORT";

    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public decimal BalanceAfter { get; private set; }
    public string? OrderNo { get; private set; }
    public string? Remark { get; private set; }
    public DateTime CreateTime { get; private set; }

    private MemberTransaction() { }

    public static MemberTransaction Create(
        long memberId, string type, decimal amount, decimal balanceAfter,
        string? orderNo, string? remark, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(type) || type.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员流水类型不能为空。");
        }

        return new MemberTransaction
        {
            MemberId = memberId,
            Type = type.Trim().ToUpperInvariant(),
            Amount = PosMath.RoundHalfUp(amount),
            BalanceAfter = PosMath.RoundHalfUp(balanceAfter),
            OrderNo = orderNo,
            Remark = remark,
            CreateTime = utcNow
        };
    }
}
