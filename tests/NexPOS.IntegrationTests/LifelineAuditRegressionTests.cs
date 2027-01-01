using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// 收银、库存、会员资产与退货核心资金生命线专项审计回归测试（覆盖 L-01 ~ L-14 与 D-047 精确小数盘点）。
/// </summary>
public sealed class LifelineAuditRegressionTests : IDisposable
{
    private readonly List<string> _tempRoots = [];

    private WanxiangStorageOptions CreateStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wx_lifeline_reg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return WanxiangStorageOptions.Resolve(explicitDataDir: Path.Combine(root, "data"), environmentName: "Testing");
    }

    private static ServiceProvider BuildProvider(WanxiangStorageOptions storage)
    {
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        return services.BuildServiceProvider();
    }

    private static async Task LoginAdminAsync(IServiceProvider sp)
    {
        await sp.GetRequiredService<AuthenticationService>()
            .LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var root in _tempRoots)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task L01_SwitchMemberOrUnconfiguredLevel_NeverLeaksClientMemberPriceOrCoupon()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var orderQuery = sp.GetRequiredService<OrderQueryService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        await goodsSvc.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(true, "VIP1"));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "洗护", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandId, catId, "L01-SKU", "洗发水", 30m, 100m, "瓶", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 30m)], "init"));

        // 普通会员（未配置该品牌等级价）
        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "普通顾客", "MEMBER", "13900010001", null, null, null, null, 50m, null, null));

        // 客户端故意残留上一位 VIP 会员的低价 60 元与 20 元券额
        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "洗发水", brandId, "L01-SKU", 1m, 60m, 20m, true, false, catId, "洗护")],
            memberId, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 100m)]);

        var trial = await cashier.TrialAsync(trialReq);
        Assert.Equal(100m, trial.FinalPayAmount);
        Assert.Equal(0m, trial.ActualCouponDeduct);

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-L01-001", trialReq, null, "普通顾客"));
        var detail = await orderQuery.GetDetailAsync(checkout.OrderNo);
        Assert.NotNull(detail);
        var line = Assert.Single(detail!.Lines);
        Assert.Equal(100m, line.GoodsPrice);
        Assert.Equal(0m, line.Coupon);
    }

    [Fact]
    public async Task L02_PartialRefund_CapsRefundAmountAtRemainingFinalSalesAmount()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refundSvc = sp.GetRequiredService<OrderRefundService>();
        var orderQuery = sp.GetRequiredService<OrderQueryService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "L02-SKU", "高端面霜", 40m, 100m, "瓶", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 40m)], "init"));

        // 2 件 × 100 = 200，手工抹零 30 -> 实付 170
        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "高端面霜", null, "L02-SKU", 2m, 100m, 0m, true, false, catId, "护肤")],
            null, 0, null, 30m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 170m)]);

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest("REQ-L02-001", trialReq, null, null));
        var detail = await orderQuery.GetDetailAsync(checkout.OrderNo);
        var lineId = detail!.Lines.Single().Id;

        // 第一次退 1 件 -> 退 100，剩余 FinalSalesAmount = 70
        var r1 = await refundSvc.RefundAsync(new RefundRequest(
            checkout.OrderNo, "RF-L02-1", false, [new RefundLineRequest(lineId, 1m)], "第一次部分退"));
        Assert.Equal(100m, r1.RefundAmount);

        // 第二次退剩余 1 件 -> 必须按剩余 FinalSalesAmount 封顶为 70，严禁退 100 导致超退 30
        var r2 = await refundSvc.RefundAsync(new RefundRequest(
            checkout.OrderNo, "RF-L02-2", false, [new RefundLineRequest(lineId, 1m)], null));
        Assert.Equal(70m, r2.RefundAmount);
        Assert.Equal(170m, r1.RefundAmount + r2.RefundAmount);

        var after = await orderQuery.GetDetailAsync(checkout.OrderNo);
        Assert.Equal(0m, after!.Header.FinalSalesAmount);
        // L-14: 第二次未传退款原因时不应覆盖第一次已有的退款原因
        Assert.Equal("第一次部分退", after.Header.RefundReason);
    }

    [Fact]
    public async Task L03_L04_BenefitPickup_RejectsCrossGoods_AndDoesNotDoubleCountComboCost()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var benefitSvc = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("品牌A", null, null));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "礼盒类", null));
        var subId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandId, catId, "L04-SUB", "套餐子品", 20m, 40m, "件", null, null, true, false, null));
        var comboId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandId, catId, "L04-COMBO", "组合礼盒", 50m, 99m, "套", null, null, true, true, null));
        await goodsSvc.AddComboItemAsync(comboId, subId, 2);
        var otherGoodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            brandId, catId, "L03-OTHER", "高价单品", 200m, 500m, "件", null, null, true, false, null));

        await invSvc.InboundAsync(new CreateInboundRequest([
            new InventoryLineInput(subId, 20, 20m),
            new InventoryLineInput(otherGoodsId, 10, 200m)
        ], "init"));
        await invSvc.ManualAdjustAsync(new ManualAdjustRequest(comboId, 10m, "套餐初始配额"));

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "权益会员", "MEMBER", "13900010002", null, null, null, null, 0m, null, null));
        var rightId = await benefitSvc.PurchaseQuantityRightAsync(new PurchaseQuantityRightRequest(
            memberId, brandId, null, "礼盒寄存", comboId, 2m, 198m, 180m, "QR-L03-001", null, null));

        // L-03: 尝试用绑定 comboId 的数量权益去提 otherGoodsId，必须拦截
        var mismatchEx = await Assert.ThrowsAsync<BusinessException>(() =>
            benefitSvc.PickupQuantityRightAsync(new PickupQuantityRightRequest(rightId, otherGoodsId, 1m, null, null)));
        Assert.Equal(BizErrorCode.ValidationFailed, mismatchEx.ErrorCode);

        // L-04: 正常提货 1 套组合礼盒，套餐主品成本应为 0，仅由子品计入 2 × 20 = 40
        var pickup = await benefitSvc.PickupQuantityRightAsync(new PickupQuantityRightRequest(rightId, comboId, 1m, "测试提货", null));
        var logs = await invSvc.QueryStockLogsAsync(new StockLogQuery(Type: "MEMBER_PICKUP"));
        var mainLog = Assert.Single(logs, x => x.GoodsId == comboId && x.OrderNo == pickup.PickupNo);
        var subLog = Assert.Single(logs, x => x.GoodsId == subId && x.OrderNo == pickup.PickupNo);
        Assert.Equal(0m, mainLog.CostPriceSnapshot);
        Assert.Equal(0m, mainLog.ImpactAmount);
        Assert.Equal(20m, subLog.CostPriceSnapshot);
        Assert.Equal(-40m, subLog.ImpactAmount);
    }

    [Fact]
    public async Task L05_PartialRefund_DecimalQuantity_PreservesExactCostImpact()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refundSvc = sp.GetRequiredService<OrderRefundService>();
        var orderQuery = sp.GetRequiredService<OrderQueryService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "茶叶", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "L05-SKU", "称重茶叶", 100m, 200m, "斤", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 100m)], "init"));

        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "称重茶叶", null, "L05-SKU", 0.5m, 200m, 0m, true, false, catId, "茶叶")],
            null, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 100m)]);

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest("REQ-L05-001", trialReq, null, null));
        var detail = await orderQuery.GetDetailAsync(checkout.OrderNo);
        var lineId = detail!.Lines.Single().Id;

        await refundSvc.RefundAsync(new RefundRequest(
            checkout.OrderNo, "RF-L05-1", false, [new RefundLineRequest(lineId, 0.5m)], "称重退货"));

        var returnLogs = await invSvc.QueryStockLogsAsync(new StockLogQuery(Barcode: "L05-SKU", Type: "RETURN"));
        var retLog = Assert.Single(returnLogs);
        Assert.Equal(0.5m, retLog.Quantity);
        Assert.Equal(50m, retLog.ImpactAmount);
    }

    [Fact]
    public async Task L09_PartialRefund_CompletingLastItemOnBalanceOrder_IsBlocked()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var benefitSvc = sp.GetRequiredService<MemberAssetBenefitService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refundSvc = sp.GetRequiredService<OrderRefundService>();
        var orderQuery = sp.GetRequiredService<OrderQueryService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "日化", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "L09-SKU", "余额测试品", 20m, 80m, "件", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 20m)], "init"));

        var memberId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "余额会员", "MEMBER", "13900010009", null, null, null, null, 0m, null, null));
        await benefitSvc.RechargeAsync(new MemberRechargeRequest(memberId, RechargeOrder.TypeBalance, 200m, 0m, 200m, null, 0, "充余额"));

        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "余额测试品", null, "L09-SKU", 1m, 80m, 0m, true, false, catId, "日化")],
            memberId, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Balance, null, 80m)]);

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest("REQ-L09-001", trialReq, null, "余额会员"));
        var detail = await orderQuery.GetDetailAsync(checkout.OrderNo);
        var lineId = detail!.Lines.Single().Id;

        // 部分退货企图把含余额支付的订单全部退完 -> 必须拦截并提示改用整单退款
        var blocked = await Assert.ThrowsAsync<BusinessException>(() =>
            refundSvc.RefundAsync(new RefundRequest(
                checkout.OrderNo, "RF-L09-PART", false, [new RefundLineRequest(lineId, 1m)], "误点部分退")));
        Assert.Equal(BizErrorCode.StateConflict, blocked.ErrorCode);
        Assert.Contains("整单退款", blocked.Message);

        // 改用整单退款 -> 成功且原路退还 80 元余额
        var full = await refundSvc.RefundAsync(new RefundRequest(
            checkout.OrderNo, "RF-L09-FULL", true, null, "改用整单退"));
        Assert.Equal(80m, full.RefundAmount);
        var memberAfter = await memberSvc.GetDetailAsync(memberId);
        Assert.Equal(200m, memberAfter!.Balance);
    }

    [Fact]
    public async Task L10_NormalCheckoutWithQdpRequestNo_UsesReqPrefixAndRestoresStockOnRefund()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refundSvc = sp.GetRequiredService<OrderRefundService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "百货", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "L10-SKU", "普通商品", 10m, 30m, "件", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 5, 10m)], "init"));

        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "普通商品", null, "L10-SKU", 2m, 30m, 0m, true, false, catId, "百货")],
            null, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 60m)]);

        // 普通结算传入 QDP 前缀幂等号，不得误生成 QDP 寄存单号
        var checkout = await cashier.CheckoutAsync(new CheckoutRequest("QDP-NORMAL-001", trialReq, null, null));
        Assert.StartsWith("REQ", checkout.OrderNo);

        var productsAfterBuy = await goodsSvc.SearchProductsAsync("L10-SKU");
        Assert.Equal(3m, Assert.Single(productsAfterBuy).Stock);

        await refundSvc.RefundAsync(new RefundRequest(checkout.OrderNo, "RF-L10-1", true, null, "整单退"));
        var productsAfterRefund = await goodsSvc.SearchProductsAsync("L10-SKU");
        Assert.Equal(5m, Assert.Single(productsAfterRefund).Stock);
    }

    [Fact]
    public async Task L13_MemberMerge_MigratesConsumeStats_AndImportRoutesToSurvivingTarget()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "百货", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "L13-SKU", "消费统计品", 10m, 50m, "件", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 10, 10m)], "init"));

        var sourceId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "旧号会员", "MEMBER", "13900010013", null, null, null, null, 0m, null, null));
        var targetId = await memberSvc.UpsertAsync(new MemberUpsertRequest(
            null, "新号会员", "MEMBER", "13900010014", null, null, null, null, 0m, null, null));

        // 来源会员先消费 1 笔 50 元
        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "消费统计品", null, "L13-SKU", 1m, 50m, 0m, true, false, catId, "百货")],
            sourceId, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 50m)]);
        await cashier.CheckoutAsync(new CheckoutRequest("REQ-L13-001", trialReq, null, "旧号会员"));

        // 合并 source -> target
        await memberSvc.MergeAsync(new MemberMergeCommand("MERGE-L13-001", sourceId, targetId, "重复建档合并"));

        var targetAfterMerge = await memberSvc.GetDetailAsync(targetId);
        Assert.Equal(50m, targetAfterMerge!.ConsumeAmount);
        Assert.Equal(1, targetAfterMerge.ConsumeTimes);

        // 再次导入来源会员旧手机号，严禁复活源会员，余额应自动归集至存活目标会员
        await memberSvc.ImportMembersAsync([
            new MemberImportRow("旧号会员", "13900010013", 100m, 20m, 0, new Dictionary<string, string>())
        ]);

        var sourceAfterImport = await memberSvc.GetDetailAsync(sourceId);
        var targetAfterImport = await memberSvc.GetDetailAsync(targetId);
        Assert.True(sourceAfterImport!.Deleted);
        Assert.Equal(0m, sourceAfterImport.Balance);
        Assert.Equal(100m, targetAfterImport!.Balance);
        Assert.Equal(20m, targetAfterImport.Coupon);
    }

    [Fact]
    public async Task D047_InventoryCheck_RecordsExactDecimalDeltaAndCostImpact()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "粮油", null));
        var goodsId = await goodsSvc.AddProductAsync(new CreateProductRequest(
            null, catId, "D047-SKU", "散装大米", 20m, 30m, "斤", null, null, true, false, null));
        await invSvc.InboundAsync(new CreateInboundRequest([new InventoryLineInput(goodsId, 11, 20m)], "init"));

        // 卖掉 0.5 斤，当前库存为 10.500 斤
        var trialReq = new TrialRequest(
            [new CartLineRequest(goodsId, "散装大米", null, "D047-SKU", 0.5m, 30m, 0m, true, false, catId, "粮油")],
            null, 0, null, 0m, false,
            [new PaymentRequest(PaymentMethod.Cash, null, 15m)]);
        await cashier.CheckoutAsync(new CheckoutRequest("REQ-D047-001", trialReq, null, null));

        // 盘点实盘为 10 斤 -> 精确小数差额 -0.500 斤，成本影响 -10.00 元
        var docNo = await invSvc.CheckAsync(new CreateCheckRequest([new InventoryLineInput(goodsId, 10, 0m)], "精确小数盘点"));
        Assert.StartsWith("PD", docNo);

        var productsAfter = await goodsSvc.SearchProductsAsync("D047-SKU");
        Assert.Equal(10m, Assert.Single(productsAfter).Stock);

        var logs = await invSvc.QueryStockLogsAsync(new StockLogQuery(Barcode: "D047-SKU", Type: "CHECK"));
        var checkLog = Assert.Single(logs);
        Assert.Equal(-0.5m, checkLog.Quantity);
        Assert.Equal(-10m, checkLog.ImpactAmount);
    }
}
