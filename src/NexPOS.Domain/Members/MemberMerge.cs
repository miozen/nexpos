using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Members;

/// <summary>
/// 会员合并审计（旧版 ums_member_merge）。merge_no 来自前端 requestNo，用于幂等回放。
/// </summary>
public sealed class MemberMerge
{
    public const string StatusPending = "PENDING";
    public const string StatusCompleted = "COMPLETED";

    public long Id { get; private set; }
    public string MergeNo { get; private set; } = string.Empty;
    public long SourceMemberId { get; private set; }
    public long TargetMemberId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public decimal SourceBalanceBefore { get; private set; }
    public decimal TargetBalanceBefore { get; private set; }
    public decimal TransferredBalance { get; private set; }
    public int TransferredUnusedCouponCount { get; private set; }
    public string Status { get; private set; } = StatusPending;
    public string OperatorName { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public DateTime? CompleteTime { get; private set; }

    private MemberMerge()
    {
    }

    public static MemberMerge Create(
        string mergeNo,
        long sourceMemberId,
        long targetMemberId,
        string reason,
        decimal sourceBalanceBefore,
        decimal targetBalanceBefore,
        int transferredUnusedCouponCount,
        string operatorName,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(mergeNo) || mergeNo.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "合并请求号不能为空且不得超过 64 个字符。");
        }

        if (sourceMemberId <= 0 || targetMemberId <= 0 || sourceMemberId == targetMemberId)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请选择两个不同的有效会员。");
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 255)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "合并原因不能为空且不得超过 255 个字符。");
        }

        return new MemberMerge
        {
            MergeNo = mergeNo.Trim(),
            SourceMemberId = sourceMemberId,
            TargetMemberId = targetMemberId,
            Reason = reason.Trim(),
            SourceBalanceBefore = PosMath.RoundHalfUp(sourceBalanceBefore, PosMath.MoneyScale),
            TargetBalanceBefore = PosMath.RoundHalfUp(targetBalanceBefore, PosMath.MoneyScale),
            TransferredBalance = PosMath.RoundHalfUp(sourceBalanceBefore, PosMath.MoneyScale),
            TransferredUnusedCouponCount = transferredUnusedCouponCount,
            Status = StatusPending,
            OperatorName = operatorName ?? string.Empty,
            CreateTime = utcNow
        };
    }

    public static MemberMerge Restore(
        long id,
        string mergeNo,
        long sourceMemberId,
        long targetMemberId,
        string reason,
        decimal sourceBalanceBefore,
        decimal targetBalanceBefore,
        decimal transferredBalance,
        int transferredUnusedCouponCount,
        string status,
        string operatorName,
        DateTime createTime,
        DateTime? completeTime)
    {
        var merge = Create(mergeNo, sourceMemberId, targetMemberId, reason, sourceBalanceBefore, targetBalanceBefore,
            transferredUnusedCouponCount, operatorName, createTime);
        merge.Id = id;
        merge.TransferredBalance = transferredBalance;
        merge.Status = status;
        merge.CompleteTime = completeTime;
        return merge;
    }

    public void Complete(DateTime utcNow)
    {
        Status = StatusCompleted;
        CompleteTime = utcNow;
    }

    public bool MatchesDirection(long sourceMemberId, long targetMemberId) =>
        SourceMemberId == sourceMemberId && TargetMemberId == targetMemberId;
}
