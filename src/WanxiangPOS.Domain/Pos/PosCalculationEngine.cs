using WanxiangPOS.Domain.Shared;

namespace WanxiangPOS.Domain.Pos;

/// <summary>
/// 统一计价引擎：1:1 复刻旧版 PosCalculationEngine.java:40-200 的五步固定顺序。
/// 试算、正式结算共用同一入口，P4 会员资产与权益复用，严禁建设第二套计价体系（D-013）。
/// 金额在内存中以 decimal 计算，中间步骤不舍入，仅最终 formatScale 统一 HALF_UP(2)。
/// </summary>
public static class PosCalculationEngine
{
    /// <summary>计价输入明细（对应旧版 CheckoutGoodsSnapshot + 会员等级价上下文）。</summary>
    public sealed class Item
    {
        public required long GoodsId { get; init; }
        public required string GoodsName { get; init; }
        public required long? BrandId { get; init; }
        /// <summary>零售价（吊牌价）。</summary>
        public required decimal RetailPrice { get; init; }
        /// <summary>实时会员价（按品牌等级取价前为售价；引擎按 memberPrices 覆盖）。</summary>
        public required decimal SalePrice { get; init; }
        /// <summary>成本价（进价/加权平均成本）。</summary>
        public required decimal CostPrice { get; init; }
        public required decimal Quantity { get; init; }
        /// <summary>是否参与整单满减（旧版 isDiscountParticipable==1）。</summary>
        public bool IsDiscountParticipable { get; init; }
        /// <summary>会员等级价（可为 null，未配置则用 salePrice）。</summary>
        public decimal? MemberPrice { get; init; }
        /// <summary>单品会员券额（可为 null，未配置则 0）。</summary>
        public decimal? CouponAmount { get; init; }
        /// <summary>是否为组合商品（仅用于库存扣减链路，引擎内无套餐公式）。</summary>
        public bool IsCombo { get; init; }
    }

    public sealed class VoucherRule
    {
        public decimal ThresholdAmount { get; init; }
        public decimal DiscountAmount { get; init; }
    }

    public sealed class Request
    {
        public required IReadOnlyList<Item> Items { get; init; }
        public int VoucherCount { get; init; }
        public VoucherRule? VoucherRule { get; init; }
        public decimal ManualDeduct { get; init; }
        /// <summary>免收会员券开关（旧版 waiveCoupon）：单品券额强制归零。</summary>
        public bool WaiveCoupon { get; init; }
    }

    /// <summary>单项计价结果。</summary>
    public sealed class ItemResult
    {
        public long GoodsId { get; init; }
        public string GoodsName { get; init; } = string.Empty;
        public decimal Quantity { get; init; }
        public decimal RetailPrice { get; init; }
        public decimal MemberPrice { get; init; }
        public decimal CostPrice { get; init; }
        public decimal SubTotalRetail { get; init; }
        public decimal SubTotalMember { get; init; }
        public decimal SubTotalPrivilege { get; init; }
        public decimal ItemTotalCost { get; init; }
        public decimal CouponAmount { get; init; }
        public decimal SubTotalCoupon { get; init; }
        public bool IsCombo { get; init; }
        public bool IsDiscountParticipable { get; init; }
    }

    /// <summary>汇总计价结果（8 个金额字段最终 HALF_UP(2)）。</summary>
    public sealed class Result
    {
        public required IReadOnlyList<ItemResult> Items { get; init; }
        public decimal TotalRetailAmount { get; init; }
        public decimal TotalMemberAmount { get; init; }
        public decimal TotalPrivilegeAmount { get; init; }
        public decimal TotalCostAmount { get; init; }
        /// <summary>实际扣券额（单品券额合计）。</summary>
        public decimal ActualCouponDeduct { get; init; }
        /// <summary>店铺承担免收额 = max(0, privilege - coupon)。</summary>
        public decimal WaivedCouponAmount { get; init; }
        /// <summary>参与满减的会员小计。</summary>
        public decimal ParticipatingAmount { get; init; }
        /// <summary>满减券抵扣额（discountAmount × 张数）。</summary>
        public decimal VoucherDeduct { get; init; }
        /// <summary>手工整单优惠。</summary>
        public decimal ManualDeduct { get; init; }
        /// <summary>最终应付 = max(0, memberAmount - voucherDeduct - manualDeduct)。</summary>
        public decimal FinalPayAmount { get; init; }
    }

    /// <summary>
    /// 五步固定顺序：initContext → calculateBasePrices → dispatchSettlementTrack → calculateMarketingDeduct → formatScale。
    /// 空 items 返回全 0 结果（旧版 :48-58 返回空 PricingResult）。
    /// </summary>
    public static Result Calculate(Request request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // step 1: initContext（校验，对应旧版 :81-85 / :99-101）
        var items = request.Items ?? [];
        foreach (var item in items)
        {
            if (item.Quantity <= 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "商品数量必须大于 0。");
            }

            if (item.MemberPrice is < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "会员价配置异常。");
            }

            if (item.CouponAmount is < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "单品券额不能为负数。");
            }
        }

        if (request.ManualDeduct < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "手工优惠不能为负数。");
        }

        if (request.VoucherCount < 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "满减券张数不能为负数。");
        }

        if (items.Count == 0)
        {
            return EmptyResult();
        }

        // step 2: calculateBasePrices（:106-128）
        var itemResults = new List<ItemResult>(items.Count);
        foreach (var item in items)
        {
            var retail = item.RetailPrice;
            var sale = item.SalePrice;
            // 会员价取配置，未配置回落为售价；倒挂回落：会员价不得高于零售价（:106-110）
            var memberPrice = item.MemberPrice ?? sale;
            if (memberPrice > retail)
            {
                memberPrice = retail;
            }

            if (memberPrice < 0m)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "会员价配置异常。");
            }

            // 单品券封顶：coupon ≤ privilege 且 ≥ 0；免券强制归零（:119-128）
            var privilege = retail - memberPrice;
            var coupon = item.CouponAmount ?? 0m;
            if (request.WaiveCoupon || privilege <= 0m)
            {
                coupon = 0m;
            }
            else if (coupon > privilege)
            {
                coupon = privilege;
            }

            if (coupon < 0m)
            {
                coupon = 0m;
            }

            itemResults.Add(new ItemResult
            {
                GoodsId = item.GoodsId,
                GoodsName = item.GoodsName,
                Quantity = item.Quantity,
                RetailPrice = retail,
                MemberPrice = memberPrice,
                CostPrice = item.CostPrice,
                SubTotalRetail = retail * item.Quantity,
                SubTotalMember = memberPrice * item.Quantity,
                SubTotalPrivilege = privilege * item.Quantity,
                ItemTotalCost = item.CostPrice * item.Quantity,
                CouponAmount = coupon,
                SubTotalCoupon = coupon * item.Quantity,
                IsCombo = item.IsCombo,
                IsDiscountParticipable = item.IsDiscountParticipable
            });
        }

        // step 3: dispatchSettlementTrack（:142-164）
        var totalRetail = itemResults.Sum(x => x.SubTotalRetail);
        var totalMember = itemResults.Sum(x => x.SubTotalMember);
        var totalPrivilege = itemResults.Sum(x => x.SubTotalPrivilege);
        var totalCost = itemResults.Sum(x => x.ItemTotalCost);
        var actualCouponDeduct = itemResults.Sum(x => x.SubTotalCoupon);
        var waivedCouponAmount = Math.Max(0m, totalPrivilege - actualCouponDeduct);
        // 只有参与满减的商品计入门槛口径（:142-151）
        var participatingAmount = itemResults
            .Where(x => x.IsDiscountParticipable)
            .Sum(x => x.SubTotalMember);

        // step 4: calculateMarketingDeduct（:167-187，含 D-02 修复）
        var voucherDeduct = 0m;
        if (request.VoucherRule is { } rule && request.VoucherCount > 0)
        {
            var thresholdTotal = rule.ThresholdAmount * request.VoucherCount;
            if (participatingAmount < thresholdTotal)
            {
                throw new BusinessException(BizErrorCode.CouponNotEnough, "满减券使用条件不足。");
            }

            voucherDeduct = rule.DiscountAmount * request.VoucherCount;
        }

        // D-02 修复：maxAllowedManual = max(0, memberAmount - voucherDeduct)，
        // 避免 voucherDeduct > memberAmount 时误报“手工优惠超限”。
        var maxAllowedManual = Math.Max(0m, totalMember - voucherDeduct);
        if (request.ManualDeduct > maxAllowedManual)
        {
            throw new BusinessException(BizErrorCode.ManualDiscountExceed, "手工优惠超出允许上限。");
        }

        var finalPay = Math.Max(0m, totalMember - voucherDeduct - request.ManualDeduct);

        // step 5: formatScale（:190-199）统一 HALF_UP(2)，仅此处舍入
        return new Result
        {
            Items = itemResults,
            TotalRetailAmount = PosMath.RoundHalfUp(totalRetail),
            TotalMemberAmount = PosMath.RoundHalfUp(totalMember),
            TotalPrivilegeAmount = PosMath.RoundHalfUp(totalPrivilege),
            TotalCostAmount = PosMath.RoundHalfUp(totalCost),
            ActualCouponDeduct = PosMath.RoundHalfUp(actualCouponDeduct),
            WaivedCouponAmount = PosMath.RoundHalfUp(waivedCouponAmount),
            ParticipatingAmount = PosMath.RoundHalfUp(participatingAmount),
            VoucherDeduct = PosMath.RoundHalfUp(voucherDeduct),
            ManualDeduct = PosMath.RoundHalfUp(request.ManualDeduct),
            FinalPayAmount = PosMath.RoundHalfUp(finalPay)
        };
    }

    private static Result EmptyResult() => new()
    {
        Items = []
    };
}
