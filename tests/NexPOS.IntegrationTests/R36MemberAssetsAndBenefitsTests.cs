using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class R36MemberAssetsAndBenefitsTests : IDisposable
{
    private readonly string _tempRoot;

    public R36MemberAssetsAndBenefitsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r36_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Recharge_Positive_And_D036_NegativeDeduction_EnforcesGuardsAndLogs()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "测试会员A", "MEMBER", "13800001111", "", "", "", "", 0m, "", null));
        var rule = await assetSvc.CreateCouponRuleAsync("满100减10", 100m, 10m);

        // 1. 余额正向充值 + 赠券
        var r1 = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, 500m, GiftCoupon: 100m, RealAmount: 500m, Remark: "充值500送100"));
        Assert.Equal(500m, r1.AfterBalance);
        Assert.Equal(100m, r1.AfterCoupon);

        // 2. D-036 余额负数扣减（正常 + 禁止同时赠券 + 超额拦截）
        var rNeg = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, -150m, Remark: "充错扣减"));
        Assert.Equal(350m, rNeg.AfterBalance);
        Assert.Equal(0m, rNeg.RealAmount);

        var negAudit = await assetSvc.GetRechargeOrderAsync(rNeg.OrderNo);
        Assert.False(negAudit.CanVoid);

        var exGift = await Assert.ThrowsAsync<BusinessException>(() =>
            assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, -10m, GiftCoupon: 5m)));
        Assert.Equal(BizErrorCode.ValidationFailed, exGift.ErrorCode);

        var exInsuf = await Assert.ThrowsAsync<BusinessException>(() =>
            assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, -400m)));
        Assert.Equal(BizErrorCode.InsufficientBalance, exInsuf.ErrorCode);

        // 3. 会员券正向直充 + D-036 负数扣减
        var c1 = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeCoupon, 200m, RealAmount: 180m));
        Assert.Equal(300m, c1.AfterCoupon);
        var cNeg = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeCoupon, -50m));
        Assert.Equal(250m, cNeg.AfterCoupon);
        var exCpn = await Assert.ThrowsAsync<BusinessException>(() =>
            assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeCoupon, -300m)));
        Assert.Equal(BizErrorCode.CouponNotEnough, exCpn.ErrorCode);

        // 4. 满减券正向发放 + D-036 负数扣减
        var v1 = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeVoucher, 0m, RuleId: rule.Id, Quantity: 3));
        Assert.Equal(3, v1.AfterUnusedVoucherCount);
        var vNeg = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeVoucher, 0m, RuleId: rule.Id, Quantity: -1));
        Assert.Equal(2, vNeg.AfterUnusedVoucherCount);
        var exV = await Assert.ThrowsAsync<BusinessException>(() =>
            assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeVoucher, 0m, RuleId: rule.Id, Quantity: -5)));
        Assert.Equal(BizErrorCode.CouponNotEnough, exV.ErrorCode);
    }

    [Fact]
    public async Task VoidRecharge_D05_PrecisionVoucherVoid_OnlyVoidsMatchingOrder()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "红冲测试会员", "MEMBER", "13800002222", "", "", "", "", 0m, "", null));
        var rule = await assetSvc.CreateCouponRuleAsync("满100减10", 100m, 10m);

        var orderA = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeVoucher, 0m, RuleId: rule.Id, Quantity: 2));
        var orderB = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeVoucher, 0m, RuleId: rule.Id, Quantity: 3));
        Assert.Equal(5, orderB.AfterUnusedVoucherCount);

        // 仅红冲 orderA，orderB 的 3 张满减券应完好无损
        var voided = await assetSvc.VoidRechargeAsync(orderA.OrderNo, "操作失误红冲");
        Assert.Equal(RechargeOrder.StatusVoid, voided.Status);
        Assert.Equal(0, voided.VoucherUnusedCount);

        var orderBAudit = await assetSvc.GetRechargeOrderAsync(orderB.OrderNo);
        Assert.Equal(3, orderBAudit.VoucherUnusedCount);

        // 重复红冲拦截
        var exRepeat = await Assert.ThrowsAsync<BusinessException>(() => assetSvc.VoidRechargeAsync(orderA.OrderNo, "重复"));
        Assert.Equal(BizErrorCode.StateConflict, exRepeat.ErrorCode);

        // 余额+赠券红冲同步收回
        var balOrder = await assetSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, 200m, GiftCoupon: 50m, RealAmount: 200m));
        await assetSvc.VoidRechargeAsync(balOrder.OrderNo, "退充");
        var detail = await memberSvc.GetDetailAsync(memberId);
        Assert.Equal(0m, detail!.Balance);
        Assert.Equal(0m, detail.Coupon);
    }

    [Fact]
    public async Task QuantityRight_Purchase_Pickup_StockDeduct_AndReturn_Lifecycle()
    {
        await using var sp = await InitAsync();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "洗护", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "6908881", "洁面乳", 15m, 38m, "支", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 20, 15m)], "初始入库"));
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "权益会员", "MEMBER", "13800003333", "", "", "", "", 0m, "", null));

        // 幂等购买
        var req = new PurchaseQuantityRightRequest(memberId, brandId, null, "10件囤货卡", goodsId, 10m, 260m, 260m, "REQ-QTY-01", "测试", "admin");
        var rightId1 = await assetSvc.PurchaseQuantityRightAsync(req);
        var rightId2 = await assetSvc.PurchaseQuantityRightAsync(req);
        Assert.Equal(rightId1, rightId2);

        // 提货 3 件 -> 扣权益余量 + 扣商品库存 + 写 MEMBER_PICKUP 流水
        var pickup = await assetSvc.PickupQuantityRightAsync(new PickupQuantityRightRequest(rightId1, goodsId, 3m, "首次提货", "admin"));
        var rights = await assetSvc.ListQuantityRightsAsync(memberId: memberId);
        Assert.Equal(7m, rights.Single().RemainingQty);
        var prodAfterPickup = (await goodsSvc.GetCatalogAsync()).Products.Single(p => p.Barcode == "6908881");
        Assert.Equal(17m, prodAfterPickup.Stock);

        // 退回 2 件 -> 恢复权益余量 + 回补库存 + 写 MEMBER_PICKUP_RETURN 流水
        await assetSvc.ReturnQuantityPickupAsync(new ReturnQuantityPickupRequest(pickup.Id, 2m, "退回2件", "admin"));
        var rightsAfterReturn = await assetSvc.ListQuantityRightsAsync(memberId: memberId);
        Assert.Equal(9m, rightsAfterReturn.Single().RemainingQty);
        var prodAfterReturn = (await goodsSvc.GetCatalogAsync()).Products.Single(p => p.Barcode == "6908881");
        Assert.Equal(19m, prodAfterReturn.Stock);
    }

    [Fact]
    public async Task AmountRight_PickupWithMakeup_AndFullRefundOnly_RejectsDuplicate()
    {
        await using var sp = await InitAsync();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("宛伊", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "6908882", "水光面膜", 40m, 130m, "盒", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 40m)], "初始入库"));
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "金额权益会员", "MEMBER", "13800004444", "", "", "", "", 0m, "", null));

        var rightId = await assetSvc.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandId, null, "100元提货包", 100m, 88m, 88m, "REQ-AMT-01", null, "admin"));

        // 提货 130 元商品 -> 扣 100 元权益 + 30 元现金补差
        var pickup = await assetSvc.PickupAmountRightAsync(new PickupAmountRightRequest(rightId, goodsId, 1m, 130m, "CASH", "补差提货", "admin"));
        Assert.Equal(100m, pickup.DeductedRightAmount);
        Assert.Equal(30m, pickup.MakeupPayAmount);

        var rightAfter = (await assetSvc.ListAmountRightsAsync(memberId: memberId)).Single();
        Assert.Equal(0m, rightAfter.RemainingAmount);
        Assert.Equal(MemberAmountRight.StatusExhausted, rightAfter.Status);

        // 整单退回 -> 额度返还至 100 且状态回到 ACTIVE
        await assetSvc.RefundAmountPickupAsync(pickup.Id, "整单退回");
        var rightRefunded = (await assetSvc.ListAmountRightsAsync(memberId: memberId)).Single();
        Assert.Equal(100m, rightRefunded.RemainingAmount);
        Assert.Equal(MemberAmountRight.StatusActive, rightRefunded.Status);

        // 重复退回抛 POS_REFUND_REPEAT
        var exRepeat = await Assert.ThrowsAsync<BusinessException>(() => assetSvc.RefundAmountPickupAsync(pickup.Id, "重复退回"));
        Assert.Equal(BizErrorCode.RefundRepeat, exRepeat.ErrorCode);
    }

    [Fact]
    public async Task TargetPlan_Contribution_ReachesTarget_AutoUpgradesBrandLevel()
    {
        await using var sp = await InitAsync();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        await goodsSvc.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY-ZS", "宛伊钻石", 1, true));
        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("宛伊", null, null));
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "升级测试会员", "MEMBER", "13800005555", "", "", "", "", 0m, "", null));

        var planId = await assetSvc.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandId, null, "累计满500晋升宛伊钻石", 500m, "WY-ZS", null, "admin"));

        var step1 = await assetSvc.RecordTargetContributionAsync(new RecordTargetContributionRequest(planId, 200m, "ORD-1", "首次消费", "admin"));
        Assert.False(step1.Upgraded);
        Assert.Equal(MemberTargetPlan.StatusActive, step1.Status);

        var step2 = await assetSvc.RecordTargetContributionAsync(new RecordTargetContributionRequest(planId, 350m, "ORD-2", "二次消费达标", "admin"));
        Assert.True(step2.Upgraded);
        Assert.Equal("WY-ZS", step2.UpgradedLevelCode);
        Assert.Equal(MemberTargetPlan.StatusAchieved, step2.Status);

        // 验证会员品牌等级矩阵已自动写入 WY-ZS
        var detail = await memberSvc.GetDetailAsync(memberId);
        Assert.NotNull(detail);
        Assert.True(detail!.BrandLevels.TryGetValue(brandId.ToString(), out var upgradedCode));
        Assert.Equal("WY-ZS", upgradedCode);
    }

    [Fact]
    public async Task PosCheckout_TargetPlan_ContributesNetBrandAmount_AutoPromotesUpgradeOnly_AndWritesRefundReviewAudit()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();
        var cashierSvc = sp.GetRequiredService<PosCashierService>();
        var refundSvc = sp.GetRequiredService<OrderRefundService>();

        await goodsSvc.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY-LV1", "银卡会员", 10, true));
        await goodsSvc.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY-LV2", "金卡会员", 20, true));

        var brandA = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("绿叶测试", null, null));
        var brandB = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("其他品牌", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));

        var goodsA = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandA, catId, "TP-A-01", "绿叶精华", 100m, 300m, "盒", "", "", true, false, null));
        var goodsB = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandB, catId, "TP-B-01", "其他商品", 50m, 100m, "盒", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(goodsA, 10, 100m), new InventoryLineInput(goodsB, 10, 50m)], "初始入库"));

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "升级测试会员", "MEMBER", "13800138991", "", "", "", "", 50m, "", null));

        // 建立目标金额 250 的金卡升级计划
        var planId = await assetSvc.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandA, null, "绿叶金卡计划", 250m, "LY-LV2", "首建计划", "admin"));

        // 1. 混合收银台候选查询应返回 brandA 计划
        var options = await assetSvc.ListCheckoutTargetPlanOptionsAsync(memberId, [brandA, brandB]);
        var opt = Assert.Single(options);
        Assert.Equal(planId, opt.PlanId);
        Assert.Equal("LY-LV2", opt.UpgradeLevelCode);

        // 2. 结账（含整单手工优惠 50 元，验证整单优惠不扣减 TARGET 进度；品牌 B 商品不计入品牌 A 计划）
        var checkout = await cashierSvc.CheckoutAsync(new CheckoutRequest(
            "REQ-TP-001",
            new TrialRequest(
                [
                    new CartLineRequest(goodsA, "绿叶精华", brandA, "TP-A-01", 1m, 300m, 0m, true, false, catId, "护肤"),
                    new CartLineRequest(goodsB, "其他商品", brandB, "TP-B-01", 1m, 100m, 0m, true, false, catId, "护肤")
                ],
                memberId, 0, null, 50m, false,
                [new PaymentRequest(PaymentMethod.Cash, null, 350m)]),
            null, "升级测试会员",
            SelectedTargetPlanIds: [planId]));

        // 验证同事务已达标晋升，且进度为品牌 A 净额 300（未扣减 50 元整单优惠，未混入品牌 B 的 100 元）
        var plans = await assetSvc.ListTargetPlansAsync(memberId: memberId);
        var achieved = Assert.Single(plans);
        Assert.Equal(300m, achieved.CurrentAmount);
        Assert.Equal(MemberTargetPlan.StatusAchieved, achieved.Status);

        var memberAfter = await memberSvc.GetDetailAsync(memberId);
        Assert.Equal("LY-LV2", memberAfter!.BrandLevels[brandA.ToString()]);

        // 3. 验证「等级只升不降」守卫：再建立一个低等级 LY-LV1 计划并达标，不得把会员从 LY-LV2 降级为 LY-LV1
        var lowerPlanId = await assetSvc.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandA, null, "低级银卡计划", 100m, "LY-LV1", null, "admin"));
        var lowerRes = await assetSvc.RecordTargetContributionAsync(new RecordTargetContributionRequest(
            lowerPlanId, 100m, null, "验证只升不降", "admin"));
        Assert.False(lowerRes.Upgraded);
        var memberNoDowngrade = await memberSvc.GetDetailAsync(memberId);
        Assert.Equal("LY-LV2", memberNoDowngrade!.BrandLevels[brandA.ToString()]);

        // 4. 订单整单退款：写入 REFUND_REVIEW_REQUIRED 复核审计，不自动降级、不扣减计划进度
        await refundSvc.RefundAsync(new RefundRequest(checkout.OrderNo, "RF-TP-001", true, null, "测试退款复核"));

        var history = await assetSvc.ListOperationHistoryAsync(memberId, "TARGET", 20);
        Assert.Contains(history, h => h.ActionCode == MemberTargetProgressLog.ActionSaleContribution
                                      && h.ReferenceNo == checkout.OrderNo
                                      && h.DetailTarget == "ORDER"
                                      && h.Delta == 300m);
        Assert.Contains(history, h => h.ActionCode == MemberTargetProgressLog.ActionRefundReviewRequired
                                      && h.ReferenceNo == checkout.OrderNo
                                      && h.DetailTarget == "ORDER"
                                      && h.Delta == 0m);

        var memberAfterRefund = await memberSvc.GetDetailAsync(memberId);
        Assert.Equal("LY-LV2", memberAfterRefund!.BrandLevels[brandA.ToString()]);
    }

    [Fact]
    public async Task BenefitOperationHistory_AndLinkedDocumentDetails_ReturnOrderPickupAndReceiptWithDictLabels()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("流水测试品牌", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandId, catId, "HIST-01", "流水测试商品", 50m, 120m, "盒", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 20, 50m)], "初始入库"));
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "流水会员", "MEMBER", "13800138992", "", "", "", "", 0m, "", null));

        // QUANTITY: 办理寄存 + 提货
        var qRightId = await assetSvc.PurchaseQuantityRightAsync(new PurchaseQuantityRightRequest(
            memberId, brandId, null, "寄存10盒", goodsId, 10m, 1000m, 1000m, null, "办理寄存", "admin"));
        var qPickup = await assetSvc.PickupQuantityRightAsync(new PickupQuantityRightRequest(
            qRightId, goodsId, 2m, "首次提货", "admin"));

        // AMOUNT: 买包 + 提货（带现金补差）
        var aRightId = await assetSvc.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandId, null, "100元权益包", 100m, 88m, 88m, null, "办理权益包", "admin"));
        var aPickup = await assetSvc.PickupAmountRightAsync(new PickupAmountRightRequest(
            aRightId, goodsId, 1m, 120m, "CASH", "补差提货", "admin"));

        // 验证三卡片首页总览
        var overview = await assetSvc.GetMemberWorkspaceOverviewAsync(memberId);
        Assert.Equal(1, overview.QuantityRightCount);
        Assert.Equal(0m, overview.AmountRemainingTotal);
        Assert.Equal(0, overview.TargetPlanCount);

        // 验证 QUANTITY 流水与 QUANTITY_PICKUP 直查
        var qHistory = await assetSvc.ListOperationHistoryAsync(memberId, "QUANTITY", 10);
        var qPickupLog = Assert.Single(qHistory, x => x.DetailTarget == "QUANTITY_PICKUP");
        Assert.Equal(qPickup.PickupNo, qPickupLog.ReferenceNo);
        var qReceipt = await assetSvc.GetQuantityPickupReceiptAsync(qPickup.PickupNo);
        Assert.Equal(qPickup.PickupNo, qReceipt.PickupNo);
        Assert.Single(qReceipt.Lines);

        // 验证 AMOUNT 流水与 AMOUNT_PICKUP + AMOUNT_RECEIPT 直查
        var aHistory = await assetSvc.ListOperationHistoryAsync(memberId, "AMOUNT", 10);
        var aPickupLog = Assert.Single(aHistory, x => x.DetailTarget == "AMOUNT_PICKUP");
        var aReceiptLog = Assert.Single(aHistory, x => x.DetailTarget == "AMOUNT_RECEIPT");

        var aPickupReceipt = await assetSvc.GetAmountPickupReceiptAsync(aPickupLog.ReferenceNo!);
        Assert.Equal(120m, aPickupReceipt.GoodsAmount);
        Assert.Equal(100m, aPickupReceipt.RightDeductAmount);
        Assert.Equal(20m, aPickupReceipt.SupplementAmount);
        Assert.Equal("现金支付", aPickupReceipt.SupplementPayMethodText);

        var aReceiptDetail = await assetSvc.GetBenefitReceiptDetailAsync("AMOUNT", aReceiptLog.ReferenceNo!);
        Assert.Equal("办理金额权益包", aReceiptDetail.ReceiptTypeText);
        Assert.Equal(100m, aReceiptDetail.TotalAmount);
        Assert.Equal(88m, aReceiptDetail.SupplementAmount);
        var pay = Assert.Single(aReceiptDetail.Payments);
        Assert.Equal("现金支付", pay.PayMethodName);
    }

    [Fact]
    public async Task DeferredQuantity_MultiItemDeposit_CreatesOrderWithoutDeductingStock_AndBatchPickupDeductsStock()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();
        var cashierSvc = sp.GetRequiredService<PosCashierService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("寄存品牌", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "洗护", null));
        var g1 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "DEP-01", "洗发水", 30m, 80m, "瓶", "", "", true, false, null));
        var g2 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "DEP-02", "沐浴露", 25m, 60m, "瓶", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(g1, 10, 30m), new InventoryLineInput(g2, 10, 25m)], "初始入库"));

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "多品寄存会员", "MEMBER", "13800138993", "", "", "", "", 0m, "", null));

        // 1. 多品寄存结算（含整单优惠 10 元 + 组合支付），生成 QDP 订单且不扣减实体库存
        var deposit = await cashierSvc.CheckoutDeferredQuantityAsync(new CheckoutRequest(
            "QDP-TEST-001",
            new TrialRequest(
                [
                    new CartLineRequest(g1, "洗发水", brandId, "DEP-01", 2m, 80m, 0m, true, false, catId, "洗护"),
                    new CartLineRequest(g2, "沐浴露", brandId, "DEP-02", 3m, 60m, 0m, true, false, catId, "洗护")
                ],
                memberId, 0, null, 10m, false,
                [
                    new PaymentRequest(PaymentMethod.Aggregate, "WECHAT", 200m),
                    new PaymentRequest(PaymentMethod.Cash, null, 130m)
                ]),
            "多品寄存", "多品寄存会员"));

        Assert.StartsWith("QDP", deposit.OrderNo);
        Assert.Equal(330m, deposit.Pricing.FinalPayAmount);

        // 校验实体库存未扣减（仍为 10）
        var catalogAfterDeposit = await goodsSvc.GetCatalogAsync();
        Assert.Equal(10m, catalogAfterDeposit.Products.Single(x => x.Id == g1).Stock);
        Assert.Equal(10m, catalogAfterDeposit.Products.Single(x => x.Id == g2).Stock);

        // 校验寄存流水关联 ORDER 单号
        var qHistory = await assetSvc.ListOperationHistoryAsync(memberId, "QUANTITY", 10);
        Assert.Contains(qHistory, h => h.ReferenceNo == deposit.OrderNo && h.DetailTarget == "ORDER");

        // 2. 一单多品提货预览 + 批量出库
        var rights = await assetSvc.ListQuantityRightsAsync(memberId: memberId);
        Assert.Equal(2, rights.Count);
        var r1 = rights.Single(r => r.GoodsId == g1);
        var r2 = rights.Single(r => r.GoodsId == g2);

        var preview = await assetSvc.PreviewQuantityPickupAsync(memberId, [new(r1.Id, 1m), new(r2.Id, 2m)]);
        Assert.Equal(2, preview.Lines.Count);
        Assert.Equal(1m, preview.Lines.Single(l => l.RightId == r1.Id).RemainingAfterPickup);
        Assert.Equal(1m, preview.Lines.Single(l => l.RightId == r2.Id).RemainingAfterPickup);

        var batch = await assetSvc.BatchPickupQuantityRightsAsync(new BatchPickupQuantityRequest(
            memberId, [new(r1.Id, 1m), new(r2.Id, 2m)], "批量提货"));
        Assert.Equal(2, batch.Lines.Count);

        // 校验实体库存已真实扣减，且提货单聚合返回 2 行明细
        var catalogAfterPickup = await goodsSvc.GetCatalogAsync();
        Assert.Equal(9m, catalogAfterPickup.Products.Single(x => x.Id == g1).Stock);
        Assert.Equal(8m, catalogAfterPickup.Products.Single(x => x.Id == g2).Stock);

        var receipt = await assetSvc.GetQuantityPickupReceiptAsync(batch.PickupNo);
        Assert.Equal(2, receipt.Lines.Count);
    }

    [Fact]
    public async Task AmountPackage_CombinedPaymentPurchase_AndSameBrandMultiItemPickupWithSupplement()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandA = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("权益品牌A", null, null));
        var brandB = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("跨品牌B", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));
        var gA1 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandA, catId, "AMT-A1", "面霜", 40m, 100m, "瓶", "", "", true, false, null));
        var gA2 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandA, catId, "AMT-A2", "眼霜", 30m, 80m, "支", "", "", true, false, null));
        var gB1 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandB, catId, "AMT-B1", "他牌精华", 50m, 120m, "瓶", "", "", true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(gA1, 10, 40m), new InventoryLineInput(gA2, 10, 30m), new InventoryLineInput(gB1, 10, 50m)], "初始入库"));

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "权益包会员", "MEMBER", "13800138994", "", "", "", "", 0m, "", null));

        // 1. 组合支付购买 150 面额（售价 120）权益包
        var rightId = await assetSvc.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandA, null, "品牌A150元包", 150m, 120m, 120m, "AR-COMBO-01", "组合支付购包", "admin",
            Payments: [new PaymentRequest(PaymentMethod.Aggregate, "WECHAT", 70m), new PaymentRequest(PaymentMethod.Cash, null, 50m)]));

        var receiptDetail = await assetSvc.GetBenefitReceiptDetailAsync("AMOUNT", "AR-COMBO-01");
        Assert.Equal(2, receiptDetail.Payments.Count);
        Assert.Contains(receiptDetail.Payments, p => p.PayMethodCode == PaymentMethod.Aggregate && p.PayTagText == "微信支付" && p.Amount == 70m);
        Assert.Contains(receiptDetail.Payments, p => p.PayMethodCode == PaymentMethod.Cash && p.Amount == 50m);

        // 2. 跨品牌拦截
        await Assert.ThrowsAsync<BusinessException>(() =>
            assetSvc.PreviewAmountPickupAsync(memberId, rightId, [new(gB1, 1m)]));

        // 3. 同品牌多品提货预览（100 + 80 = 180 -> 权益抵扣 150，补差 30，余额后 0）
        var preview = await assetSvc.PreviewAmountPickupAsync(memberId, rightId, [new(gA1, 1m), new(gA2, 1m)]);
        Assert.Equal(180m, preview.GoodsAmount);
        Assert.Equal(150m, preview.RightDeductAmount);
        Assert.Equal(30m, preview.SupplementAmount);
        Assert.Equal(0m, preview.RemainingAmountAfter);

        // 4. 补差走聚合支付确认提货
        var batch = await assetSvc.BatchPickupAmountRightAsync(new BatchPickupAmountRequest(
            memberId, rightId, [new(gA1, 1m), new(gA2, 1m)],
            Payments: [new PaymentRequest(PaymentMethod.Aggregate, "ALIPAY", 30m)],
            Remark: "多品补差提货"));

        Assert.Equal(2, batch.Lines.Count);
        var pickupReceipt = await assetSvc.GetAmountPickupReceiptAsync(batch.PickupNo);
        Assert.Equal(2, pickupReceipt.Lines.Count);
        Assert.Equal(180m, pickupReceipt.GoodsAmount);
        Assert.Equal(150m, pickupReceipt.RightDeductAmount);
        Assert.Equal(30m, pickupReceipt.SupplementAmount);
        Assert.Contains("支付宝", pickupReceipt.SupplementPayMethodText ?? string.Empty);
    }

    [Fact]
    public async Task TargetPlan_InitialProgress_AndCancelGuardBlocksWhenSubsequentFlowExists()
    {
        await using var sp = await InitAsync();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        await goodsSvc.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("TG-VIP", "目标VIP", 30, true));
        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("目标品牌", null, null));
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "目标计划会员", "MEMBER", "13800138995", "", "", "", "", 0m, "", null));

        // 1. 建立计划支持初始进度 120 / 500
        var plan1 = await assetSvc.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandId, null, "初始进度计划", 500m, "TG-VIP", "历史消费结转", "admin", InitialProgress: 120m));
        var loaded1 = (await assetSvc.ListTargetPlansAsync(memberId: memberId)).Single(x => x.Id == plan1);
        Assert.Equal(120m, loaded1.CurrentAmount);
        Assert.Equal(MemberTargetPlan.StatusActive, loaded1.Status);

        // 2. 取消原因必填校验
        await Assert.ThrowsAsync<BusinessException>(() => assetSvc.CancelTargetPlanAsync(plan1, "   "));

        // 3. 无后续流水允许取消
        await assetSvc.CancelTargetPlanAsync(plan1, "会员主动放弃");
        var cancelled1 = (await assetSvc.ListTargetPlansAsync(memberId: memberId)).Single(x => x.Id == plan1);
        Assert.Equal(MemberTargetPlan.StatusCancelled, cancelled1.Status);

        // 4. 有后续流水的进行中计划禁止取消
        var plan2 = await assetSvc.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandId, null, "有流水计划", 500m, "TG-VIP", null, "admin", InitialProgress: 50m));
        await assetSvc.RecordTargetContributionAsync(new RecordTargetContributionRequest(plan2, 100m, null, "补录消费", "admin"));

        var ex = await Assert.ThrowsAsync<BusinessException>(() => assetSvc.CancelTargetPlanAsync(plan2, "尝试取消"));
        Assert.Equal(BizErrorCode.StateConflict, ex.ErrorCode);
    }

    private async Task<ServiceProvider> InitAsync()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var user = await auth.LoginAsync("admin", "Admin@12345");
        var session = sp.GetRequiredService<CurrentUserSession>();
        session.SignIn(user);
        session.SignInAdmin(user);
        return sp;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignore temp cleanup errors
        }
    }
}
