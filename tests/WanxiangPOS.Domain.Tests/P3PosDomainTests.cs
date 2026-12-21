using WanxiangPOS.Domain.Members;
using WanxiangPOS.Domain.Pos;
using WanxiangPOS.Domain.Shared;
using Xunit;

namespace WanxiangPOS.Domain.Tests;

/// <summary>
/// P3 专用领域测试：统一计价引擎五步顺序、D-01/D-02/D-03 决策边界、
/// 支付方式全集与客显状态前的订单状态机。
/// </summary>
public sealed class P3PosDomainTests
{
    // ---------- PosCalculationEngine ----------

    [Fact]
    public void Calculate_FiveSteps_ProduceLegacyAmounts()
    {
        // 吊牌 100，会员价 80，券额 5，数量 2；参与满减；满 100 减 10 一张；手工减 5。
        var result = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items =
            [
                new PosCalculationEngine.Item
                {
                    GoodsId = 1, GoodsName = "测试商品", BrandId = 1,
                    RetailPrice = 100m, SalePrice = 100m, CostPrice = 60m,
                    Quantity = 2m, IsDiscountParticipable = true,
                    MemberPrice = 80m, CouponAmount = 5m
                }
            ],
            VoucherCount = 1,
            VoucherRule = new PosCalculationEngine.VoucherRule
            {
                ThresholdAmount = 100m, DiscountAmount = 10m
            },
            ManualDeduct = 5m
        });

        Assert.Equal(200m, result.TotalRetailAmount);
        Assert.Equal(160m, result.TotalMemberAmount);
        Assert.Equal(40m, result.TotalPrivilegeAmount);
        Assert.Equal(120m, result.TotalCostAmount);
        Assert.Equal(10m, result.ActualCouponDeduct);       // 5 × 2
        Assert.Equal(30m, result.WaivedCouponAmount);      // 40 - 10
        Assert.Equal(160m, result.ParticipatingAmount);    // 参与满减的会员小计
        Assert.Equal(10m, result.VoucherDeduct);           // 10 × 1
        Assert.Equal(5m, result.ManualDeduct);
        Assert.Equal(145m, result.FinalPayAmount);         // 160 - 10 - 5
    }

    [Fact]
    public void Calculate_MemberPriceInversion_FallsBackToRetail()
    {
        var result = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items =
            [
                new PosCalculationEngine.Item
                {
                    GoodsId = 1, GoodsName = "倒挂商品", BrandId = null,
                    RetailPrice = 80m, SalePrice = 80m, CostPrice = 50m,
                    Quantity = 1m, MemberPrice = 100m
                }
            ]
        });

        var item = Assert.Single(result.Items);
        Assert.Equal(80m, item.MemberPrice);
        Assert.Equal(80m, item.SubTotalMember);
        Assert.Equal(0m, item.SubTotalPrivilege);
        Assert.Equal(0m, item.CouponAmount);
        Assert.Equal(80m, result.FinalPayAmount);
    }

    [Fact]
    public void Calculate_CouponCappedByPrivilege_AndWaiveCouponZeroesIt()
    {
        var request = new PosCalculationEngine.Request
        {
            Items =
            [
                new PosCalculationEngine.Item
                {
                    GoodsId = 1, GoodsName = "封顶商品", BrandId = null,
                    RetailPrice = 100m, SalePrice = 100m, CostPrice = 50m,
                    Quantity = 1m, MemberPrice = 90m, CouponAmount = 50m
                }
            ]
        };

        var capped = PosCalculationEngine.Calculate(request);
        Assert.Equal(10m, Assert.Single(capped.Items).CouponAmount); // 券额封顶到优惠额 10
        Assert.Equal(10m, capped.ActualCouponDeduct);
        Assert.Equal(0m, capped.WaivedCouponAmount);

        var waived = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items = request.Items,
            WaiveCoupon = true
        });
        Assert.Equal(0m, Assert.Single(waived.Items).CouponAmount);
        Assert.Equal(0m, waived.ActualCouponDeduct);
        Assert.Equal(10m, waived.WaivedCouponAmount);
    }

    [Fact]
    public void Calculate_OnlyParticipatingItems_CountTowardVoucherThreshold()
    {
        var ex = Assert.Throws<BusinessException>(() => PosCalculationEngine.Calculate(
            new PosCalculationEngine.Request
            {
                Items =
                [
                    new PosCalculationEngine.Item
                    {
                        GoodsId = 1, GoodsName = "不参与商品", BrandId = null,
                        RetailPrice = 100m, SalePrice = 100m, CostPrice = 60m,
                        Quantity = 1m, IsDiscountParticipable = false
                    }
                ],
                VoucherCount = 1,
                VoucherRule = new PosCalculationEngine.VoucherRule
                {
                    ThresholdAmount = 100m, DiscountAmount = 10m
                }
            }));
        Assert.Equal(BizErrorCode.CouponNotEnough, ex.ErrorCode);
    }

    [Fact]
    public void Calculate_D02_ManualDeductUsesMemberMinusVoucherBound()
    {
        // member=100，voucher=110（券抵扣 > 会员小计），D-02 下 maxAllowedManual=0，
        // 手工 0 合法；旧版错误口径 member-voucher=-10 会误报超限。
        var ok = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items =
            [
                new PosCalculationEngine.Item
                {
                    GoodsId = 1, GoodsName = "D02 商品", BrandId = null,
                    RetailPrice = 100m, SalePrice = 100m, CostPrice = 60m,
                    Quantity = 1m, IsDiscountParticipable = true
                }
            ],
            VoucherCount = 1,
            VoucherRule = new PosCalculationEngine.VoucherRule
            {
                ThresholdAmount = 1m, DiscountAmount = 110m
            },
            ManualDeduct = 0m
        });
        Assert.Equal(0m, ok.FinalPayAmount);

        var ex = Assert.Throws<BusinessException>(() => PosCalculationEngine.Calculate(
            new PosCalculationEngine.Request
            {
                Items =
                [
                    new PosCalculationEngine.Item
                    {
                        GoodsId = 1, GoodsName = "D02 商品", BrandId = null,
                        RetailPrice = 100m, SalePrice = 100m, CostPrice = 60m,
                        Quantity = 1m, IsDiscountParticipable = true
                    }
                ],
                VoucherCount = 1,
                VoucherRule = new PosCalculationEngine.VoucherRule
                {
                    ThresholdAmount = 1m, DiscountAmount = 110m
                },
                ManualDeduct = 0.01m
            }));
        Assert.Equal(BizErrorCode.ManualDiscountExceed, ex.ErrorCode);
    }

    [Fact]
    public void Calculate_EmptyCart_ReturnsZeroResult()
    {
        var result = PosCalculationEngine.Calculate(new PosCalculationEngine.Request { Items = [] });
        Assert.Empty(result.Items);
        Assert.Equal(0m, result.FinalPayAmount);
        Assert.Equal(0m, result.TotalMemberAmount);
    }

    [Fact]
    public void Calculate_MidpointAmounts_AreRoundedOnlyAtFinalStep()
    {
        // 数量 0.125 × 单价 1.005 = 0.125625，门槛 0.125625 → 参与满减；
        // 中间不舍入，最终金额 HALF_UP(2) = 0.13。
        var result = PosCalculationEngine.Calculate(new PosCalculationEngine.Request
        {
            Items =
            [
                new PosCalculationEngine.Item
                {
                    GoodsId = 1, GoodsName = "精度商品", BrandId = null,
                    RetailPrice = 1.005m, SalePrice = 1.005m, CostPrice = 0.5m,
                    Quantity = 0.125m
                }
            ]
        });
        Assert.Equal(0.13m, result.TotalMemberAmount);
        Assert.Equal(0.13m, result.FinalPayAmount);
    }

    // ---------- PaymentNormalizer / D-01 ----------

    [Fact]
    public void Normalize_CashOnly_AllocatesChangeToCashLine()
    {
        var result = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Cash, OriginalAmount = 100m
            }
        ], finalPay: 78.5m, requireMemberForAsset: false);

        Assert.Equal(100m, result.TotalPaid);
        Assert.Equal(21.5m, result.ChangeAmount);
        Assert.Equal(78.5m, result.NetReceived);
        var pay = Assert.Single(result.Payments);
        Assert.Equal(78.5m, pay.NetAmount);
        Assert.Equal(21.5m, pay.ChangeAllocated);
        Assert.Equal("现金支付", pay.PayMethodName);
    }

    [Fact]
    public void Normalize_MixedPayment_ChangeOnlyFromCashAndNeverOverwritten()
    {
        // D-01：非现金 50 + 现金 100，应收 120 → 找零 30，全部落在现金行。
        var result = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, PayTag = "WECHAT", OriginalAmount = 50m
            },
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Cash, OriginalAmount = 100m
            }
        ], finalPay: 120m, requireMemberForAsset: false);

        Assert.Equal(150m, result.TotalPaid);
        Assert.Equal(30m, result.ChangeAmount);
        Assert.Equal(120m, result.NetReceived);
        Assert.Equal(0m, result.Payments[0].ChangeAllocated);
        Assert.Equal(50m, result.Payments[0].NetAmount);
        Assert.Equal(30m, result.Payments[1].ChangeAllocated);
        Assert.Equal(70m, result.Payments[1].NetAmount);
    }

    [Fact]
    public void Normalize_MultipleCashLines_AllocatesChangeInOrder()
    {
        var result = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Cash, OriginalAmount = 30m
            },
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Cash, OriginalAmount = 80m
            }
        ], finalPay: 50m, requireMemberForAsset: false);

        // cashNeed = 50：第一笔 30 全额计入净额、无找零；第二笔 80 保留 20、找零 60。
        Assert.Equal(60m, result.ChangeAmount);
        Assert.Equal(0m, result.Payments[0].ChangeAllocated);
        Assert.Equal(30m, result.Payments[0].NetAmount);
        Assert.Equal(60m, result.Payments[1].ChangeAllocated);
        Assert.Equal(20m, result.Payments[1].NetAmount);
        Assert.Equal(50m, result.NetReceived);
    }

    [Fact]
    public void Normalize_NonCashOverpay_IsRejected()
    {
        var ex = Assert.Throws<BusinessException>(() => PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, PayTag = "ALIPAY", OriginalAmount = 100m
            }
        ], finalPay: 80m, requireMemberForAsset: false));
        Assert.Equal(BizErrorCode.PaymentNotEnough, ex.ErrorCode);
        Assert.Contains("套现", ex.Message);
    }

    [Fact]
    public void Normalize_BalanceRequiresMember_AndTagValidation()
    {
        var noMember = Assert.Throws<BusinessException>(() => PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Balance, OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false));
        Assert.Equal(BizErrorCode.InsufficientBalance, noMember.ErrorCode);

        var badAggregate = Assert.Throws<BusinessException>(() => PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false));
        Assert.Equal(BizErrorCode.ValidationFailed, badAggregate.ErrorCode);

        var badTag = Assert.Throws<BusinessException>(() => PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Cash, PayTag = "WECHAT", OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false));
        Assert.Equal(BizErrorCode.ValidationFailed, badTag.ErrorCode);
    }

    [Fact]
    public void Normalize_PayTagName_FallsBackThroughThreeLevels()
    {
        var byTag = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, PayTag = "NONGXIN", OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false,
           payMethodNames: new Dictionary<string, string> { [PaymentMethod.Aggregate] = "聚合支付" },
           paySubTagNames: new Dictionary<string, string> { ["NONGXIN"] = "农信扫码" });
        Assert.Equal("农信扫码", Assert.Single(byTag.Payments).PayMethodName);

        var byMethod = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, PayTag = "ABC", OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false,
           payMethodNames: new Dictionary<string, string> { [PaymentMethod.Aggregate] = "聚合支付" });
        Assert.Equal("聚合支付", Assert.Single(byMethod.Payments).PayMethodName);

        var byCode = PaymentNormalizer.Normalize(
        [
            new PaymentNormalizer.PaymentInput
            {
                PayMethodCode = PaymentMethod.Aggregate, PayTag = "WEIDIAN", OriginalAmount = 10m
            }
        ], finalPay: 10m, requireMemberForAsset: false);
        Assert.Equal("聚合扫码", Assert.Single(byCode.Payments).PayMethodName);
    }

    [Fact]
    public void PaymentMethod_KnownTags_ContainLegacyFullSet()
    {
        Assert.Equal(new[] { "ABC", "ALIPAY", "NONGXIN", "WECHAT", "WEIDIAN" },
            PaymentMethod.KnownPayTags.OrderBy(x => x));
        Assert.True(PaymentMethod.CashMethod.IsAllowChange);
        Assert.True(PaymentMethod.BalanceMethod.IsAsset);
        Assert.False(PaymentMethod.AggregateMethod.IsAllowChange);
        Assert.Equal(PaymentMethod.Cash, PaymentMethod.FromCode(" cash ")?.Code);
        Assert.Null(PaymentMethod.FromCode("UNKNOWN"));
    }

    // ---------- SalesOrder / D-03 ----------

    private static SalesOrder CreateOrderForRefund() => SalesOrder.Create(
        "REQ2026120200010001", "req-1", "测试会员", 1, false, SalesOrder.StatusPaid,
        costAmount: 60m, totalAmount: 100m, payAmount: 90m,
        couponAmount: 10m, finalSalesAmount: 90m, useVoucherAmount: 10m,
        manualDiscountAmount: 5m, retailAmount: 100m, memberAmount: 90m,
        privilegeAmount: 10m, actualCouponDeduct: 10m, waivedCouponAmount: 0m,
        remark: null, paymentTime: DateTime.UtcNow, createBy: "tester", utcNow: DateTime.UtcNow);

    [Fact]
    public void D03_UpgradeToFullRefund_KeepsAmountFields()
    {
        var order = CreateOrderForRefund();
        order.ApplyPartialRefund(30m, 20m, couponAmountDelta: 3m, couponDeductDelta: 3m, DateTime.UtcNow);
        Assert.Equal(SalesOrder.StatusPartialRefunded, order.Status);
        Assert.Equal(60m, order.FinalSalesAmount);

        order.UpgradeToFullRefundKeepAmount(DateTime.UtcNow);

        Assert.Equal(SalesOrder.StatusRefunded, order.Status);
        Assert.Equal(60m, order.FinalSalesAmount);   // D-03：不清零
        Assert.Equal(40m, order.CostAmount);
        Assert.Equal(7m, order.CouponAmount);
        Assert.Equal(10m, order.UseVoucherAmount);
        Assert.Equal(5m, order.ManualDiscountAmount);
    }

    [Fact]
    public void ApplyFullRefund_ClearsAllAmountFields()
    {
        var order = CreateOrderForRefund();
        order.ApplyFullRefund(DateTime.UtcNow);

        Assert.Equal(SalesOrder.StatusRefunded, order.Status);
        Assert.Equal(0m, order.FinalSalesAmount);
        Assert.Equal(0m, order.CostAmount);
        Assert.Equal(0m, order.CouponAmount);
        Assert.Equal(0m, order.ActualCouponDeduct);
        Assert.Equal(0m, order.UseVoucherAmount);
        Assert.Equal(0m, order.ManualDiscountAmount);
        Assert.Equal(0m, order.WaivedCouponAmount);
        Assert.NotNull(order.CompletionTime);
    }

    [Fact]
    public void RefundReason_IsTrimmedAndPersistable()
    {
        var order = CreateOrderForRefund();
        order.SetRefundReason("  多扫商品  ");
        Assert.Equal("多扫商品", order.RefundReason);

        order.SetRefundReason("  ");
        Assert.Null(order.RefundReason);
    }

    [Fact]
    public void SalesOrder_RestoreCompatibility_KeepsLegacyProjection()
    {
        var created = DateTime.UtcNow;
        var order = SalesOrder.Restore(42, "REQ-LEGACY", 7, "PAID", created);
        Assert.Equal(42, order.Id);
        Assert.Equal("REQ-LEGACY", order.OrderNo);
        Assert.Equal(7, order.MemberId);
        Assert.Equal("PAID", order.Status);
        Assert.Equal(created, order.CreateTime);
    }

    [Fact]
    public void OrderStatus_FullEnumAndLegacyCase_ArePreserved()
    {
        Assert.Equal("UNPAID", SalesOrder.StatusUnpaid);
        Assert.Equal("PAID", SalesOrder.StatusPaid);
        Assert.Equal("PARTIAL_REFUNDED", SalesOrder.StatusPartialRefunded);
        Assert.Equal("REFUNDED", SalesOrder.StatusRefunded);
        Assert.Equal("CLOSED", SalesOrder.StatusClosed);
        Assert.Equal("RETURN", SalesOrder.StatusReturn);

        var order = CreateOrderForRefund();
        Assert.True(order.CanRefund());
        order.ApplyFullRefund(DateTime.UtcNow);
        Assert.False(order.CanRefund());
    }
}
