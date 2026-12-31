using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// S4 业务一致性整改专项回归测试：覆盖 P0（DEF-001/027/034）及 Batch-1 ~ Batch-6 核心 P1/P2 修复。
/// </summary>
public sealed class S4RemediationRegressionTests : IDisposable
{
    private readonly List<string> _tempRoots = [];

    private WanxiangStorageOptions CreateStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wx_s4_reg_{Guid.NewGuid():N}");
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
        SqliteConnection.ClearAllPools();
        foreach (var root in _tempRoots)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Def001_003_004_005_006_GoodsEditPreservesCost_GeneratesMnemonic_EnforcesStatusAndComboGuards()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();

        // DEF-005: 分类重名校验
        var catId = await goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "日用品", null));
        await Assert.ThrowsAsync<BusinessException>(() =>
            goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "日用品", null)));

        // DEF-006: 自动生成中文拼音首字母助记码
        var productId = await goods.AddProductAsync(new CreateProductRequest(
            null, catId, "S4-G-01", "绿叶矿泉水", 12m, 20m, "瓶", "500ml", "原商品描述", true, false));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 12.5m)], "首次入库"));

        // DEF-003: SOLD_OUT 状态允许保存且入库自动恢复 SALE
        await goods.UpdateProductAsync(productId, new UpdateProductRequest(
            null, catId, "S4-G-01", "绿叶天然矿泉水", 12m, 22m, "瓶", "500ml", "原商品描述", true, false, Product.StatusSoldOut));

        // DEF-001: 编辑保存后 AvgCostPrice / LastPurchasePrice / Description 均保留，MnemonicCode 自动刷新
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT avg_cost_price, last_purchase_price, description, mnemonic_code, status FROM product WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", productId);
            using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1250L, reader.GetInt64(0)); // 12.50 preserved!
            Assert.Equal(1250L, reader.GetInt64(1)); // 12.50 preserved!
            Assert.Equal("原商品描述", reader.GetString(2));
            Assert.Equal("LYTRKQS", reader.GetString(3));
            Assert.Equal(Product.StatusSoldOut, reader.GetString(4));
        }

        // 入库后 SOLD_OUT 自动恢复 SALE
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 2, 12.5m)], "补货"));
        var catalog = await goods.GetCatalogAsync();
        Assert.Equal(Product.StatusSale, catalog.Products.Single(x => x.Id == productId).Status);

        // DEF-004: 套餐不可降级为普通商品，且不可嵌套套餐
        var comboA = await goods.AddProductAsync(new CreateProductRequest(
            null, catId, "S4-CMB-A", "组合A", 20m, 35m, null, null, null, true, true));
        var comboB = await goods.AddProductAsync(new CreateProductRequest(
            null, catId, "S4-CMB-B", "组合B", 30m, 50m, null, null, null, true, true));
        await goods.AddComboItemAsync(comboA, productId, 1);

        await goods.UpdateProductAsync(comboA, new UpdateProductRequest(
            null, catId, "S4-CMB-A", "组合A改名", 20m, 36m, null, null, null, true, false, Product.StatusSale));
        var afterCombo = (await goods.GetCatalogAsync()).Products.Single(x => x.Id == comboA);
        Assert.True(afterCombo.IsCombo);

        await Assert.ThrowsAsync<BusinessException>(() => goods.AddComboItemAsync(comboA, comboB, 1));
    }

    [Fact]
    public async Task Def002_GoodsExcelTemplateImportAndExport_RoundTripsMatrixAndRespectsBrandCouponSwitch()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP", "金卡会员", 1, true));
        var greenBrandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶严选", null, null));
        await goods.SetBrandPricingAsync(greenBrandId, new SetBrandPricingRequest(true, "VIP"));

        var template = await goods.BuildExportTemplateAsync();
        Assert.Contains("[金卡会员] 会员价", template.Headers);
        Assert.Contains("[金卡会员] 用券额", template.Headers);

        var importResult = await goods.ImportGoodsAsync([
            new GoodsImportRow("IMP-001", "洗面奶", "绿叶严选", "护肤", "支", "100g", 15m, 30m, "在售", true, "导入测试",
                new Dictionary<string, (decimal, decimal)> { ["金卡会员"] = (25m, 5m) }),
            new GoodsImportRow("IMP-002", "普通牙刷", "普通品牌", "个护", "支", null, 5m, 12m, "在售", true, null,
                new Dictionary<string, (decimal, decimal)> { ["VIP"] = (10m, 3m) }) // 普通品牌 couponEnabled=false，券额应钳制为0
        ]);

        Assert.Equal(2, importResult.CreatedCount);
        Assert.Equal(0, importResult.SkippedCount);

        var exported = await goods.ExportGoodsAsync();
        Assert.Equal(2, exported.Rows.Count);

        var products = (await goods.GetCatalogAsync()).Products;
        var p1 = products.Single(x => x.Barcode == "IMP-001");
        var p2 = products.Single(x => x.Barcode == "IMP-002");
        var lp1 = Assert.Single(await goods.GetLevelPricesAsync(p1.Id));
        var lp2 = Assert.Single(await goods.GetLevelPricesAsync(p2.Id));
        Assert.Equal(25m, lp1.MemberPrice);
        Assert.Equal(5m, lp1.MemberCoupon);
        Assert.Equal(10m, lp2.MemberPrice);
        Assert.Equal(0m, lp2.MemberCoupon);
    }

    [Fact]
    public async Task Def024_026_032_034_PosNetAmountChange_ZeroYuanCheckout_SalesQtyAndBrandCouponGuard()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        var normalBrandId = await goods.AddBrandAsync(new CreateProductBrandRequest("非用券品牌", null, null));
        var productId = await goods.AddProductAsync(new CreateProductRequest(
            normalBrandId, null, "S4-POS-1", "收银测试品", 30m, 80m, null, null, null, true, false));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 30m)], "备货"));

        // DEF-024 + DEF-034 + DEF-032: 现金实付 100 找零 20（净收 80），非用券品牌传 CouponAmount=10 不生效
        var order = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-S4-POS-1",
            new TrialRequest(
                Items: [new CartLineRequest(productId, "收银测试品", normalBrandId, "S4-POS-1", 1m, 80m, 10m, true, false, null, null)],
                MemberId: null, VoucherCount: 0, VoucherRule: null, ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 100m)]),
            Remark: null, MemberName: null));
        Assert.Equal(80m, order.Pricing.FinalPayAmount);
        Assert.Equal(20m, order.Pricing.ChangeAmount);

        // DEF-034: 财务今日汇总与交接班必须统计净收 80，而非毛收 100
        var today = await finance.GetFinanceTodayAsync(DateTime.Today);
        Assert.Equal(80m, today.PayBreakdown.Where(x => x.ChannelCode == "CASH").Sum(x => x.Amount));
        var shift = await finance.GetShiftHandoverAsync(DateTime.Today, DateTime.Today.AddDays(1));
        Assert.Equal(80m, shift.CashPay);

        // DEF-032: XS- 单据 total_qty 为正数，product.sales 递增；退款后递减
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var c1 = conn.CreateCommand();
            c1.CommandText = "SELECT total_qty FROM inventory_doc WHERE doc_no=$no";
            c1.Parameters.AddWithValue("$no", $"XS-{order.OrderNo}");
            Assert.Equal(1L, Convert.ToInt64(await c1.ExecuteScalarAsync()));

            using var c2 = conn.CreateCommand();
            c2.CommandText = "SELECT sales FROM product WHERE id=$id";
            c2.Parameters.AddWithValue("$id", productId);
            Assert.Equal(1L, Convert.ToInt64(await c2.ExecuteScalarAsync()));
        }

        await refund.RefundAsync(new RefundRequest(order.OrderNo, "REQ-S4-RFD-1", true, null, "退货"));
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var c = conn.CreateCommand();
            c.CommandText = "SELECT sales FROM product WHERE id=$id";
            c.Parameters.AddWithValue("$id", productId);
            Assert.Equal(0L, Convert.ToInt64(await c.ExecuteScalarAsync()));
        }

        // DEF-026: 0 元结账（手工整单减免至 0，空支付明细）允许完成
        var zeroOrder = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-S4-ZERO-1",
            new TrialRequest(
                Items: [new CartLineRequest(productId, "收银测试品", normalBrandId, "S4-POS-1", 1m, 80m, 0m, true, false, null, null)],
                MemberId: null, VoucherCount: 0, VoucherRule: null, ManualDeduct: 80m, WaiveCoupon: false,
                Payments: []),
            Remark: "0元赠品单", MemberName: null));
        Assert.Equal(0m, zeroOrder.Pricing.FinalPayAmount);
    }

    [Fact]
    public async Task Def016_017_019_020_029_BenefitPickupStockAndRefund_RechargeVoidGuard_AndPermissionChecks()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();
        var session = sp.GetRequiredService<CurrentUserSession>();

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("权益品牌", null, null));
        var prodId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, null, "S4-BNF-1", "权益商品", 40m, 100m, null, null, null, true, false));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(prodId, 10, 40m)], "备货"));

        var memberId = await members.UpsertAsync(new MemberUpsertRequest(
            null, "权益测试会员", "NORMAL", "13900139099", null, null, null, null, 0m, null, null));

        // 充值余额 200
        var rech = await assets.RechargeAsync(new MemberRechargeRequest(memberId, "BALANCE", 200m, 0m, 200m, null, 0, "现金充值"));
        // DEF-017: 红冲必须填原因
        await Assert.ThrowsAsync<BusinessException>(() => assets.VoidRechargeAsync(rech.OrderNo, "   "));

        // 购买金额权益包（面额 100，售价 80，余额支付）
        var pkgId = await assets.SaveAmountPackageAsync(new SaveAmountPackageRequest(null, brandId, "100元包", 100m, 80m, true, 1, null));
        var right = await assets.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandId, pkgId, "100元包", 100m, 80m, 80m, "REQ-AMT-PKG-1", "买包", null,
            [new PaymentRequest(PaymentMethod.Balance, null, 80m)]));

        // DEF-019: 金额权益提货 2 件（原价 200，权益抵 100，补差 100 用余额支付）
        var pickup = await assets.BatchPickupAmountRightAsync(new BatchPickupAmountRequest(
            memberId,
            right,
            [new AmountPickupLineInput(prodId, 2m)],
            [new PaymentRequest(PaymentMethod.Balance, null, 100m)],
            "补差提货"));

        // 库存应从 10 扣减至 8，余额从 200 - 80 - 100 = 20
        var stockAfterPickup = (await goods.GetCatalogAsync()).Products.Single(x => x.Id == prodId).Stock;
        Assert.Equal(8m, stockAfterPickup);
        Assert.Equal(20m, (await members.ListMembersAsync(new MemberQuery(null, null, "13900139099", null))).Items.Single().Balance);

        // DEF-019 + DEF-020: 提货退货应回补库存至 10、恢复权益余额 100、并退回余额补差 100（余额回到 120）
        await assets.RefundAmountPickupAsync(pickup.Lines[0].Id, "客户退回");
        var stockAfterRefund = (await goods.GetCatalogAsync()).Products.Single(x => x.Id == prodId).Stock;
        Assert.Equal(10m, stockAfterRefund);
        Assert.Equal(120m, (await members.ListMembersAsync(new MemberQuery(null, null, "13900139099", null))).Items.Single().Balance);

        // DEF-016 + DEF-029: 未登录会话调用财务与权益服务应被 Application 层拒绝
        session.SignOut();
        await Assert.ThrowsAsync<BusinessException>(() => finance.GetDashboardSummaryAsync("today"));
        await Assert.ThrowsAsync<BusinessException>(() => assets.ListCouponRulesAsync());
    }

    [Fact]
    public async Task Def008_013_MemberRankSortAndTurnoverSnapshotRefresh()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var members = sp.GetRequiredService<MemberManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();

        var m1 = await members.UpsertAsync(new MemberUpsertRequest(null, "低消费", "NORMAL", "13800000001", null, null, null, null, 0m, null, null));
        var m2 = await members.UpsertAsync(new MemberUpsertRequest(null, "高消费", "NORMAL", "13800000002", null, null, null, null, 0m, null, null));
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE member_profile SET consume_amount = 5000 WHERE id = $m1; UPDATE member_profile SET consume_amount = 25000 WHERE id = $m2;";
            cmd.Parameters.AddWithValue("$m1", m1);
            cmd.Parameters.AddWithValue("$m2", m2);
            await cmd.ExecuteNonQueryAsync();
        }

        // DEF-013: 传 camelCase "consumeAmount" 必须按消费额降序，高消费排第一
        var ranks = await members.GetRanksAsync("consumeAmount");
        Assert.Equal("高消费", ranks[0].Name);

        // DEF-008: 周转预警刷新快照可正常落库
        await inventory.RefreshTodayTurnoverSnapshotAsync();
        var todayLocal = DateTime.Now.ToString("yyyy-MM-dd");
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM turnover_warning_snapshot WHERE snapshot_date LIKE $d";
            cmd.Parameters.AddWithValue("$d", $"{todayLocal}%");
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task S4R2_Def020_035_MultiLineAmountPickup_NoDoubleBalanceRefund_AndNoDoubleFinanceCount()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("多品权益品牌", null, null));
        var prodA = await goods.AddProductAsync(new CreateProductRequest(brandId, null, "MP-A", "多品A", 30m, 80m, null, null, null, true, false));
        var prodB = await goods.AddProductAsync(new CreateProductRequest(brandId, null, "MP-B", "多品B", 50m, 120m, null, null, null, true, false));
        await inventory.InboundAsync(new CreateInboundRequest([
            new InventoryLineInput(prodA, 10, 30m),
            new InventoryLineInput(prodB, 10, 50m)
        ], "备货"));

        var memberId = await members.UpsertAsync(new MemberUpsertRequest(
            null, "多品补差会员", "NORMAL", "13900139001", null, null, null, null, 0m, null, null));
        // 充值余额 200（扫码备注避免干扰现金钱箱）
        await assets.RechargeAsync(new MemberRechargeRequest(memberId, "BALANCE", 200m, 0m, 200m, null, 0, "微信充值"));

        // 购买 100 元权益包（用余额 80 支付，剩余额 120）
        var pkgId = await assets.SaveAmountPackageAsync(new SaveAmountPackageRequest(null, brandId, "100元包", 100m, 80m, true, 1, null));
        var rightId = await assets.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandId, pkgId, "100元包", 100m, 80m, 80m, "REQ-MP-PKG-1", "买包", null,
            [new PaymentRequest(PaymentMethod.Balance, null, 80m)]));

        // 一单多品提货：A(80) + B(120) = 200；权益抵 100；补差 100 = 余额 60 + 现金 40（提货后余额应为 120 - 60 = 60）
        var batch = await assets.BatchPickupAmountRightAsync(new BatchPickupAmountRequest(
            memberId,
            rightId,
            [new AmountPickupLineInput(prodA, 1m), new AmountPickupLineInput(prodB, 1m)],
            [new PaymentRequest(PaymentMethod.Balance, null, 60m), new PaymentRequest(PaymentMethod.Cash, null, 40m)],
            "多品混合补差"));

        Assert.Equal(2, batch.Lines.Count);
        Assert.All(batch.Lines, l => Assert.True(l.Id > 0));
        Assert.Equal(60m, (await members.ListMembersAsync(new MemberQuery(null, null, "13900139001", null))).Items.Single().Balance);

        // DEF-035: 多品批次外部补差在交接班与财务总览中均只能计一次现金 40（绝不重复统计）
        var shift = await finance.GetShiftHandoverAsync(DateTime.Today, DateTime.Today.AddDays(1));
        Assert.Equal(40m, shift.ExpectedCashDrawerAmount);
        var overview = await finance.GetFinanceOverviewAsync(DateTime.Today, DateTime.Today);
        // 外部流入 = 充值 200 + 提货外部补差 40 = 240（权益包由余额 80 支付不计外部流入）
        Assert.Equal(240m, overview.ExternalInflow);

        // DEF-020: 通过第 2 行 ID 发起整单退回，会员余额必须精确退回 60（回到 120，绝不双退）
        await assets.RefundAmountPickupAsync(batch.Lines[1].Id, "多品整单退回");
        Assert.Equal(120m, (await members.ListMembersAsync(new MemberQuery(null, null, "13900139001", null))).Items.Single().Balance);
        var products = (await goods.GetCatalogAsync()).Products;
        Assert.Equal(10m, products.Single(x => x.Id == prodA).Stock);
        Assert.Equal(10m, products.Single(x => x.Id == prodB).Stock);
    }

    [Fact]
    public async Task S4R2_Def025_016_029_019_002_032_036_EndToEndVerification()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();
        var marketing = sp.GetRequiredService<MarketingCouponService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();
        var session = sp.GetRequiredService<CurrentUserSession>();

        // DEF-002: 更新已有绿叶商品且表格品牌列留空时，应继承原品牌 CouponEnabled 开关不误清零券额
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP", "金卡", 1, true));
        var greenBrandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶保留品牌", null, null));
        await goods.SetBrandPricingAsync(greenBrandId, new SetBrandPricingRequest(true, "VIP"));
        var pGreen = await goods.AddProductAsync(new CreateProductRequest(
            greenBrandId, null, "S4R2-G1", "绿叶商品", 10m, 50m, null, null, null, true, false));
        await goods.ImportGoodsAsync([
            new GoodsImportRow("S4R2-G1", "绿叶商品改名", null, null, null, null, 10m, 50m, "在售", true, null,
                new Dictionary<string, (decimal, decimal)> { ["VIP"] = (40m, 8m) })
        ]);
        var lpGreen = Assert.Single(await goods.GetLevelPricesAsync(pGreen));
        Assert.Equal(8m, lpGreen.MemberCoupon);

        // DEF-032: 套餐销售与退货 InventoryDoc 成本对称（按子品成本累加）
        var subId = await goods.AddProductAsync(new CreateProductRequest(null, null, "S4R2-SUB", "子品", 20m, 40m, null, null, null, true, false));
        var comboId = await goods.AddProductAsync(new CreateProductRequest(null, null, "S4R2-CMB", "对称套餐", 0m, 90m, null, null, null, true, true));
        await goods.AddComboItemAsync(comboId, subId, 2);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(subId, 20, 20m)], "子品入库"));
        await inventory.ManualAdjustAsync(new ManualAdjustRequest(comboId, 10m, "套餐配额"));

        var cmbOrder = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-S4R2-CMB",
            new TrialRequest(
                Items: [new CartLineRequest(comboId, "对称套餐", null, "S4R2-CMB", 2m, null, null, true, true, null, null)],
                MemberId: null, VoucherCount: 0, VoucherRule: null, ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 180m)]),
            null, null));
        await refund.RefundAsync(new RefundRequest(cmbOrder.OrderNo, "REQ-S4R2-CMB-RFD", true, null, "套餐退货"));

        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var c1 = conn.CreateCommand();
            c1.CommandText = "SELECT total_amount FROM inventory_doc WHERE doc_no=$no";
            c1.Parameters.AddWithValue("$no", $"XS-{cmbOrder.OrderNo}");
            Assert.Equal(-8000L, Convert.ToInt64(await c1.ExecuteScalarAsync())); // 2 combos * 2 subs * 20 = -80.00

            using var c2 = conn.CreateCommand();
            c2.CommandText = "SELECT total_amount FROM inventory_doc WHERE doc_type='RETURN' ORDER BY id DESC LIMIT 1";
            Assert.Equal(8000L, Convert.ToInt64(await c2.ExecuteScalarAsync())); // +80.00 symmetric!
        }

        // DEF-025: 多规则满减券按 RuleId 精准核销 + 服务端按 DB 权威减免额计算
        var r1 = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "满100减10", 100m, 10m, 30, true, null));
        var r2 = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "满150减30", 150m, 30m, 30, true, null));
        var memberId = await members.UpsertAsync(new MemberUpsertRequest(null, "多券会员", "NORMAL", "13900139002", null, null, null, null, 0m, null, null));
        await marketing.BatchIssueVouchersAsync(new BatchIssueVoucherRequest([memberId], r1, 1, "发券1"));
        await marketing.BatchIssueVouchersAsync(new BatchIssueVoucherRequest([memberId], r2, 1, "发券2"));

        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(pGreen, 20, 10m)], "入库"));
        var vOrder = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-S4R2-VCH",
            new TrialRequest(
                Items: [new CartLineRequest(pGreen, "绿叶商品改名", greenBrandId, "S4R2-G1", 4m, 50m, 0m, true, false, null, null)],
                MemberId: memberId, VoucherCount: 1,
                // 前端篡改传 999 减免额，后端应以 r2 的 DB 规则 30 为准且仅核销 r2
                VoucherRule: new VoucherRuleRequest(150m, 999m, r2),
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 170m)]),
            null, "多券会员"));
        Assert.Equal(30m, vOrder.Pricing.VoucherDeduct);
        Assert.Equal(170m, vOrder.Pricing.FinalPayAmount);
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var c1 = conn.CreateCommand();
            c1.CommandText = "SELECT status FROM member_coupon WHERE member_id=$m AND rule_id=$r";
            c1.Parameters.AddWithValue("$m", memberId);
            c1.Parameters.AddWithValue("$r", r1);
            Assert.Equal("UNUSED", Convert.ToString(await c1.ExecuteScalarAsync()));

            using var c2 = conn.CreateCommand();
            c2.CommandText = "SELECT status FROM member_coupon WHERE member_id=$m AND rule_id=$r";
            c2.Parameters.AddWithValue("$m", memberId);
            c2.Parameters.AddWithValue("$r", r2);
            Assert.Equal("USED", Convert.ToString(await c2.ExecuteScalarAsync()));
        }

        // DEF-019: 单品数量权益提货/退回写入 MP-/MPR- 单据，批量数量提货返回真实主键 ID
        var qtyRightId = await assets.PurchaseQuantityRightAsync(new PurchaseQuantityRightRequest(
            memberId, greenBrandId, null, "测试寄存", pGreen, 5m, 200m, 200m, "REQ-QR-1", "寄存", null));
        var singleQp = await assets.PickupQuantityRightAsync(new PickupQuantityRightRequest(qtyRightId, pGreen, 1m, "单品提货", null));
        await assets.ReturnQuantityPickupAsync(new ReturnQuantityPickupRequest(singleQp.Id, 1m, "单品退回", null));
        var batchQp = await assets.BatchPickupQuantityRightsAsync(new BatchPickupQuantityRequest(
            memberId, [new QuantityPickupLineInput(qtyRightId, 1m)], "批量提货", null));
        Assert.True(batchQp.Lines[0].Id > 0);
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var c1 = conn.CreateCommand();
            c1.CommandText = "SELECT COUNT(*) FROM inventory_doc WHERE doc_no=$no";
            c1.Parameters.AddWithValue("$no", $"MP-{singleQp.PickupNo}");
            Assert.Equal(1L, Convert.ToInt64(await c1.ExecuteScalarAsync()));

            using var c2 = conn.CreateCommand();
            c2.CommandText = "SELECT COUNT(*) FROM inventory_doc WHERE doc_type='MEMBER_PICKUP_RETURN' AND doc_no LIKE 'MPR%'";
            Assert.Equal(1L, Convert.ToInt64(await c2.ExecuteScalarAsync()));
        }

        // DEF-036: 跨日退款仅归属退款当日班次与财务，不污染原下单历史班次
        var yesterday = DateTime.Today.AddDays(-1);
        var crossOrder = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-S4R2-CROSS",
            new TrialRequest(
                Items: [new CartLineRequest(pGreen, "绿叶商品改名", greenBrandId, "S4R2-G1", 2m, 50m, 0m, true, false, null, null)],
                MemberId: null, VoucherCount: 0, VoucherRule: null, ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 100m)]),
            null, null));
        // 将下单/支付时间回拨至昨日中午，今日办理退款
        var yestUtc = yesterday.AddHours(12).ToUniversalTime();
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sales_order SET payment_time=$t, create_time=$t, update_time=$t WHERE order_no=$no";
            cmd.Parameters.AddWithValue("$t", yestUtc.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$no", crossOrder.OrderNo);
            await cmd.ExecuteNonQueryAsync();
        }
        await refund.RefundAsync(new RefundRequest(crossOrder.OrderNo, "REQ-S4R2-CROSS-RFD", true, null, "跨日退货"));

        var yestShift = await finance.GetShiftHandoverAsync(yesterday, yesterday.AddDays(1).AddSeconds(-1));
        Assert.Equal(100m, yestShift.CashPay);
        Assert.Equal(0m, yestShift.RefundAmount);
        Assert.Equal(0m, yestShift.CashRefundAmount);
        Assert.Equal(100m, yestShift.ExpectedCashDrawerAmount);

        var todayOverview = await finance.GetFinanceOverviewAsync(DateTime.Today, DateTime.Today);
        // 今日外部退款 = cmbOrder(180) + crossOrder(100) = 280
        Assert.Equal(280m, todayOverview.ExternalRefund);

        // DEF-016 & DEF-029: 全量补齐权限校验（未登录会话对新加固接口全部拒绝）
        session.SignOut();
        await Assert.ThrowsAsync<BusinessException>(() => assets.ListBenefitTiersAsync());
        await Assert.ThrowsAsync<BusinessException>(() => assets.PurchaseAmountRightAsync(
            new PurchaseAmountRightRequest(memberId, greenBrandId, null, "包", 100m, 80m, 80m, null, null, null)));
        await Assert.ThrowsAsync<BusinessException>(() => assets.GetBenefitReceiptDetailAsync("AMOUNT", "AR-1"));
        await Assert.ThrowsAsync<BusinessException>(() => finance.ListOrdersInPeriodAsync(DateTime.Today, DateTime.Today));
        await Assert.ThrowsAsync<BusinessException>(() => finance.GetTrafficAnalysisAsync());
        await Assert.ThrowsAsync<BusinessException>(() => finance.GetTideAnalysisAsync());
    }
}
