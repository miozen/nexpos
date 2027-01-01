using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Pos;

/// <summary>
/// 支付归一与找零分摊：1:1 复刻旧版 CheckoutPricingService.java:55-106 的路径 A。
/// D-01 修复（D-012）：将支付规范化与找零分摊合并为单一原子步骤，
/// 严禁旧版 CheckoutPaymentService.preProcessPayments 的全零找零覆写行为。
/// </summary>
public static class PaymentNormalizer
{
    public sealed class PaymentInput
    {
        public required string PayMethodCode { get; init; }
        /// <summary>聚合支付的支付子标签（如 WECHAT/NONGXIN），非聚合须为空。</summary>
        public string? PayTag { get; init; }
        /// <summary>原始实收（现金行可含溢付部分）。</summary>
        public required decimal OriginalAmount { get; init; }
    }

    public sealed class NormalizedPayment
    {
        public required string PayMethodCode { get; init; }
        public string? PayTag { get; init; }
        /// <summary>原始实收。</summary>
        public required decimal OriginalAmount { get; init; }
        /// <summary>净入账（现金行扣除分摊找零后）。</summary>
        public decimal NetAmount { get; init; }
        /// <summary>分摊到该支付行的找零（仅现金行 > 0）。</summary>
        public decimal ChangeAllocated { get; init; }
        public required string PayMethodName { get; init; }
    }

    public sealed class Result
    {
        public required IReadOnlyList<NormalizedPayment> Payments { get; init; }
        /// <summary>总实收。</summary>
        public decimal TotalPaid { get; init; }
        /// <summary>总找零 = totalPaid - finalPay（仅现金溢付）。</summary>
        public decimal ChangeAmount { get; init; }
        /// <summary>净入账合计 = totalPaid - changeAmount。</summary>
        public decimal NetReceived { get; init; }
    }

    /// <summary>
    /// 归一化组合支付并计算找零。校验规则对齐 CheckoutValidationService.java:56-79：
    /// 未知支付方式拒绝；AGGREGATE 必带 payTag、非聚合禁带 payTag；无 >0 支付项拒绝。
    /// </summary>
    /// <param name="payments">支付明细。</param>
    /// <param name="finalPay">应收（计价引擎最终应付，已 HALF_UP 2 位）。</param>
    /// <param name="requireMemberForAsset">是否有会员绑定（资产支付必须会员）。</param>
    /// <param name="payMethodNames">支付方式名称字典（code → 名称），用于三级兜底第一级。可为 null。</param>
    public static Result Normalize(
        IReadOnlyList<PaymentInput> payments,
        decimal finalPay,
        bool requireMemberForAsset,
        IReadOnlyDictionary<string, string>? payMethodNames = null,
        IReadOnlyDictionary<string, string>? paySubTagNames = null)
    {
        ArgumentNullException.ThrowIfNull(payments);
        finalPay = PosMath.RoundHalfUp(finalPay);

        // 过滤 payAmount <= 0（旧版 :55）；L-14: 入口即按 MoneyScale(2) 归一，消除分位精度抖动；DEF-026：零元结算允许空支付
        var positives = payments
            .Select(p => new PaymentInput
            {
                PayMethodCode = p.PayMethodCode,
                PayTag = p.PayTag,
                OriginalAmount = PosMath.RoundHalfUp(p.OriginalAmount)
            })
            .Where(p => p.OriginalAmount > 0m)
            .ToList();
        if (positives.Count == 0)
        {
            if (finalPay == 0m)
            {
                return new Result
                {
                    Payments = [],
                    TotalPaid = 0m,
                    ChangeAmount = 0m,
                    NetReceived = 0m
                };
            }

            throw new BusinessException(BizErrorCode.PaymentNotEnough, "支付方式不能为空或无有效支付金额。");
        }

        var normalizedInputs = new List<(PaymentInput Input, PaymentMethod Method)>(positives.Count);
        foreach (var p in positives)
        {
            var method = PaymentMethod.FromCode(p.PayMethodCode)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"未知支付方式：{p.PayMethodCode}");

            if (method.Code == PaymentMethod.Aggregate && string.IsNullOrWhiteSpace(p.PayTag))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "聚合支付必须提供支付子标签。");
            }

            if (method.Code != PaymentMethod.Aggregate && !string.IsNullOrWhiteSpace(p.PayTag))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "非聚合支付不得携带支付子标签。");
            }

            if (method.IsAsset && !requireMemberForAsset)
            {
                throw new BusinessException(BizErrorCode.InsufficientBalance, "余额支付必须绑定会员。");
            }

            normalizedInputs.Add((p, method));
        }

        var totalPaid = PosMath.RoundHalfUp(positives.Sum(p => p.OriginalAmount));
        if (totalPaid < finalPay)
        {
            throw new BusinessException(BizErrorCode.PaymentNotEnough, "实付金额不足。");
        }

        // 非现金超额拦截（旧版 :78-80 套现风险）
        var nonCashPaid = normalizedInputs
            .Where(x => !x.Method.IsAllowChange)
            .Sum(x => x.Input.OriginalAmount);
        if (nonCashPaid > finalPay)
        {
            throw new BusinessException(BizErrorCode.PaymentNotEnough, "非现金支付不得超额（套现风险）。");
        }

        var change = PosMath.RoundHalfUp(totalPaid - finalPay);

        // 现金行需要保留的净额 = max(0, finalPay - 非现金实收)。
        // 找零只来自现金溢付，按现金行顺序分摊（旧版 :83-99）。
        var cashNeed = PosMath.RoundHalfUp(Math.Max(0m, finalPay - nonCashPaid));
        var remainingNeed = cashNeed;
        var results = new List<NormalizedPayment>(normalizedInputs.Count);
        foreach (var (input, method) in normalizedInputs)
        {
            var allocated = 0m;
            var net = PosMath.RoundHalfUp(input.OriginalAmount);
            if (method.IsAllowChange)
            {
                var original = PosMath.RoundHalfUp(input.OriginalAmount);
                var keep = Math.Min(original, remainingNeed);
                allocated = PosMath.RoundHalfUp(original - keep);
                remainingNeed = PosMath.RoundHalfUp(remainingNeed - keep);
                net = keep;
            }

            results.Add(new NormalizedPayment
            {
                PayMethodCode = method.Code,
                PayTag = input.PayTag?.Trim().ToUpperInvariant(),
                OriginalAmount = PosMath.RoundHalfUp(input.OriginalAmount),
                NetAmount = net,
                ChangeAllocated = allocated,
                PayMethodName = ResolveName(method.Code, input.PayTag, payMethodNames, paySubTagNames)
            });
        }

        return new Result
        {
            Payments = results,
            TotalPaid = totalPaid,
            ChangeAmount = change,
            NetReceived = PosMath.RoundHalfUp(totalPaid - change)
        };
    }

    /// <summary>支付名称三级兜底：paySubTag 字典 → pos_payment_method → 其他渠道(code)。</summary>
    private static string ResolveName(
        string code,
        string? payTag,
        IReadOnlyDictionary<string, string>? payMethodNames,
        IReadOnlyDictionary<string, string>? paySubTagNames)
    {
        if (!string.IsNullOrWhiteSpace(payTag) && paySubTagNames is not null &&
            paySubTagNames.TryGetValue(payTag.Trim().ToUpperInvariant(), out var subName) &&
            !string.IsNullOrWhiteSpace(subName))
        {
            return subName;
        }

        if (payMethodNames is not null &&
            payMethodNames.TryGetValue(code, out var methodName) &&
            !string.IsNullOrWhiteSpace(methodName))
        {
            return methodName;
        }

        return code switch
        {
            PaymentMethod.Cash => "现金支付",
            PaymentMethod.Balance => "本金余额",
            PaymentMethod.Aggregate => "聚合扫码",
            _ => $"其他渠道({code})"
        };
    }
}
