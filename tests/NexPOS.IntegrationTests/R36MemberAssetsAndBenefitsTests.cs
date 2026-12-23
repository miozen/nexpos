using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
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
