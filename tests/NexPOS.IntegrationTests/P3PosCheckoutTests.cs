using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using NexPOS.Infrastructure.Persistence;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// P3 收银交易集成测试：真实 SQLite + DI + Application。
/// 覆盖结算 request_no 幂等成功回放、支付找零落库、退款幂等防重、
/// D-03 部分退升级整单退保留金额、D-027 #5 退款原因落库与读取。
/// </summary>
public sealed class P3PosCheckoutTests : IDisposable
{
    private readonly string _tempRoot;

    public P3PosCheckoutTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_p3_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Checkout_IsIdempotentByRequestNo_AndPersistsChange()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        var productId = await AddProductAsync(goods, "P3-CHK-1", "收银商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var request = new CheckoutRequest(
            "REQ-P3-IDEMPOTENT-1",
            new TrialRequest(
                Items: [Cart(productId, "收银商品", quantity: 1m)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 120m)]),
            Remark: null, MemberName: null);

        var first = await cashier.CheckoutAsync(request);
        Assert.False(first.Replayed);
        Assert.StartsWith("REQ", first.OrderNo);
        Assert.Equal(21, first.OrderNo.Length); // REQ(3) + yyyyMMddHHmmss(14) + 日序号(4)
        Assert.Equal(100m, first.Pricing.FinalPayAmount);
        Assert.Equal(20m, first.Pricing.ChangeAmount);
        Assert.Equal(100m, first.Pricing.NetReceived);
        Assert.Equal("PAID", first.Status);

        // 幂等回放：同 request_no 返回同一订单，不重复建单、不重复扣库。
        var replay = await cashier.CheckoutAsync(request);
        Assert.True(replay.Replayed);
        Assert.Equal(first.OrderNo, replay.OrderNo);
        Assert.Equal(first.OrderId, replay.OrderId);
        Assert.Equal(100m, replay.Pricing.FinalPayAmount);

        // 库存只扣一次：10 - 1 = 9
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT stock FROM product WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", productId);
            var stock = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            Assert.Equal(9000L, stock);
        }

        // 支付流水 findZero 不被覆盖：原始 120 / 净入账 100 / 找零 20
        var query = sp.GetRequiredService<OrderQueryService>();
        var detail = await query.GetDetailAsync(first.OrderNo);
        Assert.NotNull(detail);
        var pay = Assert.Single(detail!.Payments);
        Assert.Equal(120m, pay.OriginalAmount);
        Assert.Equal(100m, pay.NetAmount);
        Assert.Equal(20m, pay.ChangeAllocated);
    }

    [Fact]
    public async Task Refund_IsIdempotentReject_AndFullRefundRestoresStock()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();

        var productId = await AddProductAsync(goods, "P3-RFD-1", "退款商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-REFUND-1",
            new TrialRequest(
                Items: [Cart(productId, "退款商品", quantity: 2m)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 200m)]),
            Remark: null, MemberName: null));

        var refundReq = new RefundRequest(checkout.OrderNo, "REQ-P3-REFUND-REQ-1",
            FullRefund: true, Lines: null, RefundReason: "重复扫码，整单退回");

        var result = await refund.RefundAsync(refundReq);
        Assert.False(result.Replayed);
        Assert.Equal("REFUNDED", result.Status);
        Assert.Equal(200m, result.RefundAmount);
        Assert.Equal(RefundIdempotent.BizFullRefund, result.BizType);

        // 重复退款：拒绝而非回放（POS_REFUND_REPEAT）
        var repeat = await Assert.ThrowsAsync<BusinessException>(() => refund.RefundAsync(refundReq));
        Assert.Equal(BizErrorCode.RefundRepeat, repeat.ErrorCode);
        Assert.Equal("POS_REFUND_REPEAT", repeat.ErrorCode.ToCodeString());

        // 库存回补：10 - 2 + 2 = 10
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT stock FROM product WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", productId);
            Assert.Equal(10000L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task PartialRefund_UpgradeToFull_KeepsAmounts_AndPersistsRefundReason()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var query = sp.GetRequiredService<OrderQueryService>();

        var productId = await AddProductAsync(goods, "P3-PRF-1", "部分退商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        // 2 件 × 100，手工优惠 10 → 实付 190。手工优惠是 D-03「优惠字段保留」的验证锚点。
        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-PARTIAL-1",
            new TrialRequest(
                Items: [Cart(productId, "部分退商品", quantity: 2m)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 10m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 190m)]),
            Remark: null, MemberName: null));

        var detailBefore = await query.GetDetailAsync(checkout.OrderNo);
        Assert.NotNull(detailBefore);
        var lineId = Assert.Single(detailBefore!.Lines).Id;

        // 第一次部分退 1 件：状态 PARTIAL_REFUNDED，优惠字段仍保留。
        var first = await refund.RefundAsync(new RefundRequest(
            checkout.OrderNo, "REQ-P3-PARTIAL-REQ-1", FullRefund: false,
            Lines: [new RefundLineRequest(lineId, 1m)], RefundReason: "部分退货"));
        Assert.Equal("PARTIAL_REFUNDED", first.Status);
        Assert.Equal(100m, first.RefundAmount);

        var middle = await query.GetDetailAsync(checkout.OrderNo);
        Assert.Equal("PARTIAL_REFUNDED", middle!.Header.Status);
        Assert.Equal(10m, CheckManualDiscount(checkout.OrderNo, storage)); // 手工优惠未被部分退清零

        // 第二次部分退剩余 1 件：触发升级整单退（D-03 只改状态，不清零优惠字段；L-02 按剩余实付 90 封顶防止超退）。
        var result = await refund.RefundAsync(new RefundRequest(
            checkout.OrderNo, "REQ-P3-PARTIAL-REQ-2", FullRefund: false,
            Lines: [new RefundLineRequest(lineId, 1m)], RefundReason: "整单质量退货"));
        Assert.Equal("REFUNDED", result.Status); // 升级为整单退状态
        Assert.Equal(90m, result.RefundAmount);

        var detailAfter = await query.GetDetailAsync(checkout.OrderNo);
        Assert.NotNull(detailAfter);
        Assert.Equal("REFUNDED", detailAfter!.Header.Status);
        Assert.Equal("整单质量退货", detailAfter.Header.RefundReason); // D-027 #5 退款原因
        // D-03 关键：升级整单退后优惠字段仍保留（旧版 ApplyFullRefund 会清零 7 个金额字段）。
        Assert.Equal(10m, CheckManualDiscount(checkout.OrderNo, storage));
        Assert.Equal(2m, Assert.Single(detailAfter.Lines).ReturnQuantity);
    }

    [Fact]
    public async Task Refund_RejectsInvalidQty_AndStatus()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var query = sp.GetRequiredService<OrderQueryService>();

        var productId = await AddProductAsync(goods, "P3-INV-1", "校验商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-INVALID-1",
            new TrialRequest(
                Items: [Cart(productId, "校验商品", quantity: 1m)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 100m)]),
            Remark: null, MemberName: null));

        var detail = await query.GetDetailAsync(checkout.OrderNo);
        var lineId = Assert.Single(detail!.Lines).Id;

        var qtyInvalid = await Assert.ThrowsAsync<BusinessException>(() => refund.RefundAsync(
            new RefundRequest(checkout.OrderNo, "REQ-P3-INVALID-QTY", false,
                [new RefundLineRequest(lineId, 5m)], null)));
        Assert.Equal(BizErrorCode.RefundQtyInvalid, qtyInvalid.ErrorCode);

        // 已整单退的订单再次部分退：状态不允许
        await refund.RefundAsync(new RefundRequest(checkout.OrderNo, "REQ-P3-FULL", true, null, null));
        var statusInvalid = await Assert.ThrowsAsync<BusinessException>(() => refund.RefundAsync(
            new RefundRequest(checkout.OrderNo, "REQ-P3-STATUS", false,
                [new RefundLineRequest(lineId, 1m)], null)));
        Assert.Equal(BizErrorCode.RefundStatusInvalid, statusInvalid.ErrorCode);
    }

    [Fact]
    public async Task Checkout_RejectsCashShortfall_AndNonCashOverpay()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        var productId = await AddProductAsync(goods, "P3-SHORT-1", "校验商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var shortfall = await Assert.ThrowsAsync<BusinessException>(() => cashier.CheckoutAsync(
            new CheckoutRequest("REQ-P3-SHORT",
                new TrialRequest([Cart(productId, "校验商品", 1m)], null, 0, null, 0m, false,
                    [new PaymentRequest(PaymentMethod.Cash, null, 99m)]), null, null)));
        Assert.Equal(BizErrorCode.PaymentNotEnough, shortfall.ErrorCode);

        var overpay = await Assert.ThrowsAsync<BusinessException>(() => cashier.CheckoutAsync(
            new CheckoutRequest("REQ-P3-OVERPAY",
                new TrialRequest([Cart(productId, "校验商品", 1m)], null, 0, null, 0m, false,
                    [new PaymentRequest(PaymentMethod.Aggregate, "WECHAT", 101m)]), null, null)));
        Assert.Equal(BizErrorCode.PaymentNotEnough, overpay.ErrorCode);
    }

    [Fact]
    public async Task BuildReceipt_AggregatesOrderPayAndPrintConfig()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var query = sp.GetRequiredService<OrderQueryService>();
        var storeConfig = sp.GetRequiredService<NexPOS.Application.System.StoreConfigService>();

        // 自定义小票配置抬头/脚注
        await storeConfig.UpdatePrintConfigAsync(new NexPOS.Application.System.UpdatePrintConfigRequest(
            "测试门店", "0755-9999", "深圳", "欢迎", "欢迎再来", true, true));

        var productId = await AddProductAsync(goods, "P3-RCP-1", "小票商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-RECEIPT-1",
            new TrialRequest(
                Items: [Cart(productId, "小票商品", quantity: 2m)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 250m)]),
            Remark: null, MemberName: null));

        var receipt = await query.BuildReceiptAsync(checkout.OrderNo);
        Assert.NotNull(receipt);
        Assert.Equal("测试门店", receipt!.Header);
        Assert.Equal("欢迎再来", receipt.FooterText);
        Assert.True(receipt.AutoPrint);
        Assert.True(receipt.OpenCashDrawer);
        Assert.Equal(checkout.OrderNo, receipt.OrderNo);
        Assert.Equal("小票商品", Assert.Single(receipt.Lines).Name);
        Assert.Equal(2m, Assert.Single(receipt.Lines).Quantity);
        Assert.Equal(200m, receipt.FinalPayAmount);
        Assert.Equal(50m, receipt.ChangeAmount);
        Assert.Equal("现金支付", Assert.Single(receipt.Payments).Name);
    }

    [Fact]
    public async Task Trial_AllowsEmptyPayment_WhileCheckoutRequiresIt()
    {
        // D-028：试算不要求支付方式，旧版 /pos/trial 纯算金额与优惠
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        var productId = await AddProductAsync(goods, "P3-TRIAL-1", "试算商品", 60m, 100m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 60m)], "备货"));

        var trialRequest = new TrialRequest(
            Items: [Cart(productId, "试算商品", quantity: 2m)],
            MemberId: null, VoucherCount: 0, VoucherRule: null,
            ManualDeduct: 0m, WaiveCoupon: false,
            Payments: []); // 无支付信息

        var trial = await cashier.TrialAsync(trialRequest);
        Assert.Equal(200m, trial.FinalPayAmount);
        Assert.Equal(0m, trial.TotalPaid);
        Assert.Equal(0m, trial.ChangeAmount);
        Assert.Empty(trial.Payments);

        // 结算同样请求（无支付）必须拒绝
        var ex = await Assert.ThrowsAsync<BusinessException>(() => cashier.CheckoutAsync(
            new CheckoutRequest("REQ-P3-TRIAL-NO-PAY", trialRequest, null, null)));
        Assert.Equal(BizErrorCode.PaymentNotEnough, ex.ErrorCode);
    }

    [Fact]
    public async Task CustomerDisplayConfig_RoundTripsFourFields()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var service = sp.GetRequiredService<NexPOS.Application.System.CustomerDisplayConfigService>();

        var defaults = await service.GetAsync();
        Assert.Equal("欢迎光临", defaults.WelcomeText);
        Assert.Equal("CASH,BALANCE,AGGREGATE", defaults.PaymentCodes);

        await service.UpdateAsync(new NexPOS.Application.System.UpdateCustomerDisplayConfigRequest(
            "尊贵顾客欢迎光临", "满200减20", "新品上架|会员专享", "CASH,AGGREGATE"));

        var saved = await service.GetAsync();
        Assert.Equal("尊贵顾客欢迎光临", saved.WelcomeText);
        Assert.Equal("满200减20", saved.PromoThreshold);
        Assert.Equal("新品上架|会员专享", saved.PromoTemplate);
        Assert.Equal("CASH,AGGREGATE", saved.PaymentCodes);

        // 客显读取无需权限（GetForDisplayAsync），值一致
        var forDisplay = await service.GetForDisplayAsync();
        Assert.Equal(saved.WelcomeText, forDisplay.WelcomeText);
    }

    [Fact]
    public async Task ComboCheckoutAndRefund_DeductsAndRestoresSubStock_AndWritesInventoryDocsAndLogs()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();

        var subId = await AddProductAsync(goods, "P3-SUB-1", "套餐子商品", 20m, 40m);
        var comboId = await goods.AddProductAsync(new CreateProductRequest(
            null, null, "P3-CMB-1", "组合套餐", 40m, 70m, null, null, null, true, true));
        await goods.AddComboItemAsync(comboId, subId, 2);

        // DEF-011: 组合套餐不可直接执行仓储入库单，子商品通过入库单备货，套餐可售配额通过审计手工调整设置
        await inventory.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(subId, 10, 20m)], "备货"));
        await inventory.ManualAdjustAsync(new ManualAdjustRequest(comboId, 5m, "设置套餐可售配额"));

        var checkout = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-COMBO-1",
            new TrialRequest(
                Items: [new CartLineRequest(comboId, "组合套餐", null, "P3-CMB-1", 2m, null, null, true, true, null, null)],
                MemberId: null, VoucherCount: 0, VoucherRule: null,
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 140m)]),
            Remark: null, MemberName: null));

        // 销售扣库：套餐配额 5-2=3，子品实物 10-(2*2)=6；写 XS- 单据与 SALE 流水
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            Assert.Equal(3000L, QueryScalarLong(conn, "SELECT stock FROM product WHERE id=$id", comboId));
            Assert.Equal(6000L, QueryScalarLong(conn, "SELECT stock FROM product WHERE id=$id", subId));
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT COUNT(*) FROM inventory_doc WHERE doc_type='SALE' AND doc_no=$no", $"XS-{checkout.OrderNo}"));
            Assert.Equal(2L, QueryScalarLong(conn, "SELECT COUNT(*) FROM stock_log WHERE type='SALE' AND order_no=$no", checkout.OrderNo));
        }

        // 整单退款回库：套餐配额 3+2=5，子品实物 6+4=10；写 TH 单据与 RETURN 流水
        await refund.RefundAsync(new RefundRequest(checkout.OrderNo, "REQ-P3-COMBO-RFD", true, null, "套餐退货"));

        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            Assert.Equal(5000L, QueryScalarLong(conn, "SELECT stock FROM product WHERE id=$id", comboId));
            Assert.Equal(10000L, QueryScalarLong(conn, "SELECT stock FROM product WHERE id=$id", subId));
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT COUNT(*) FROM inventory_doc WHERE doc_type='RETURN'"));
            Assert.Equal(2L, QueryScalarLong(conn, "SELECT COUNT(*) FROM stock_log WHERE type='RETURN' AND order_no=$no", checkout.OrderNo));
        }
    }

    [Fact]
    public async Task MemberCheckoutAndRefund_FullVsPartial_MatchesLegacyAssetSemantics()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var query = sp.GetRequiredService<OrderQueryService>();
        var members = sp.GetRequiredService<NexPOS.Application.Members.MemberManagementService>();

        var couponBrandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶用券品牌", null, null));
        await goods.SetBrandPricingAsync(couponBrandId, new SetBrandPricingRequest(true, "VIP"));
        var productId = await goods.AddProductAsync(new CreateProductRequest(
            couponBrandId, null, "P3-MBR-1", "会员商品", 50m, 100m, null, null, null, true, false,
            [new LevelPriceInput("VIP", 90m, 10m)]));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 10, 50m)], "备货"));

        var memberId = await members.UpsertAsync(new NexPOS.Application.Members.MemberUpsertRequest(
            null, "测试会员", "VIP", "13800138000", null, null, null, null, 50m, null,
            new Dictionary<string, string> { [couponBrandId.ToString()] = "VIP" }));
        // 预设 100 元余额、2 张未使用满减券
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE member_profile SET balance = 10000, coupon = 5000 WHERE id = $id;
                INSERT INTO member_coupon (member_id, rule_id, status, get_time) VALUES ($id, 1, 'UNUSED', '2026-12-01T00:00:00Z');
                INSERT INTO member_coupon (member_id, rule_id, status, get_time) VALUES ($id, 1, 'UNUSED', '2026-12-01T00:01:00Z');
                """;
            cmd.Parameters.AddWithValue("$id", memberId);
            await cmd.ExecuteNonQueryAsync();
        }

        // 订单 A：2 件×100（会员价 90，单品券 10）+ 1 张满减券（门槛 100 减 20）+ 余额 60 + 现金 100 → 应付 160
        var orderA = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-MBR-A",
            new TrialRequest(
                Items: [new CartLineRequest(productId, "会员商品", couponBrandId, "P3-MBR-1", 2m, 90m, 10m, true, false, null, null)],
                MemberId: memberId, VoucherCount: 1, VoucherRule: new VoucherRuleRequest(100m, 20m),
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Balance, null, 60m), new PaymentRequest(PaymentMethod.Cash, null, 100m)]),
            Remark: null, MemberName: "测试会员"));

        // 核验：balance=40，coupon=30，consume_coupon=20，consume_amount=160，consume_times=1，1 张券已标 USED 且带 order_no
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            Assert.Equal(4000L, QueryScalarLong(conn, "SELECT balance FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(3000L, QueryScalarLong(conn, "SELECT coupon FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(2000L, QueryScalarLong(conn, "SELECT consume_coupon FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(16000L, QueryScalarLong(conn, "SELECT consume_amount FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT consume_times FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT COUNT(*) FROM member_coupon WHERE member_id=$id AND status='USED' AND order_no=$no", memberId, orderA.OrderNo));
        }

        // 部分退 1 件（DEF-027 修复后）：退消费额 GoodsPrice*1=90（160-90=70）与单品券 10；不退余额、不退满减券、不加 cancel_times
        var detailA = await query.GetDetailAsync(orderA.OrderNo);
        var lineIdA = Assert.Single(detailA!.Lines).Id;
        await refund.RefundAsync(new RefundRequest(orderA.OrderNo, "REQ-P3-MBR-PARTIAL", false, [new RefundLineRequest(lineIdA, 1m)], "部分退"));

        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            Assert.Equal(4000L, QueryScalarLong(conn, "SELECT balance FROM member_profile WHERE id=$id", memberId)); // 余额不变
            Assert.Equal(4000L, QueryScalarLong(conn, "SELECT coupon FROM member_profile WHERE id=$id", memberId)); // 单品券 +10
            Assert.Equal(1000L, QueryScalarLong(conn, "SELECT consume_coupon FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(7000L, QueryScalarLong(conn, "SELECT consume_amount FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(0L, QueryScalarLong(conn, "SELECT cancel_times FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT COUNT(*) FROM member_coupon WHERE member_id=$id AND status='USED' AND order_no=$no", memberId, orderA.OrderNo)); // 满减券未退
        }

        // 订单 B：1 件×100（无等级价，零售价 100，无单品券）+ 1 张满减券（门槛 100 减 20）+ 余额 40 + 现金 40 → 应付 80，然后整单退
        var productIdB = await goods.AddProductAsync(new CreateProductRequest(
            null, null, "P3-MBR-2", "普通满减商品", 50m, 100m, null, null, null, true, false));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productIdB, 10, 50m)], "备货"));
        var orderB = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-P3-MBR-B",
            new TrialRequest(
                Items: [new CartLineRequest(productIdB, "普通满减商品", null, "P3-MBR-2", 1m, 100m, 0m, true, false, null, null)],
                MemberId: memberId, VoucherCount: 1, VoucherRule: new VoucherRuleRequest(100m, 20m),
                ManualDeduct: 0m, WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Balance, null, 40m), new PaymentRequest(PaymentMethod.Cash, null, 40m)]),
            Remark: null, MemberName: "测试会员"));

        await refund.RefundAsync(new RefundRequest(orderB.OrderNo, "REQ-P3-MBR-FULL", true, null, "整单退"));

        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            Assert.Equal(4000L, QueryScalarLong(conn, "SELECT balance FROM member_profile WHERE id=$id", memberId)); // 40 - 40 + 40 = 40
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT cancel_times FROM member_profile WHERE id=$id", memberId));
            Assert.Equal(0L, QueryScalarLong(conn, "SELECT COUNT(*) FROM member_coupon WHERE member_id=$id AND order_no=$no", memberId, orderB.OrderNo)); // 原券已还原 UNUSED 并清空 order_no
            Assert.Equal(1L, QueryScalarLong(conn, "SELECT COUNT(*) FROM member_coupon WHERE member_id=$id AND status='UNUSED'", memberId));
        }
    }

    [Fact]
    public async Task Checkout_PersistsPurchaseAndSalePriceSnapshot_AndOrderDetailReturnsFullAudit()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var invSvc = sp.GetRequiredService<InventoryManagementService>();
        var pos = sp.GetRequiredService<PosCashierService>();
        var query = sp.GetRequiredService<OrderQueryService>();
        var dictSvc = sp.GetRequiredService<SystemDictService>();

        // 创建 paySubTag 字典项验证扫码子标签中文翻译
        await dictSvc.UpsertDetailAsync(new UpsertSysDictDetailRequest(null, "paySubTag", "NONGXIN", "农信扫码", null, 1, false));

        // 建品（进价 3.20，吊牌价 9.50）并采购入库使移动加权平均成本 = 3.59
        var productId = await AddProductAsync(goodsSvc, "6955470960313", "日用卫生巾", 3.20m, 9.50m);
        await invSvc.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(productId, 10, 3.59m)],
            "入库测试"));

        var checkout = await pos.CheckoutAsync(new CheckoutRequest(
            "REQ-AUDIT-COST-01",
            new TrialRequest(
                [Cart(productId, "日用卫生巾", 2m, memberPrice: 6.30m)],
                MemberId: null,
                VoucherCount: 0,
                VoucherRule: null,
                ManualDeduct: 0m,
                WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Aggregate, "NONGXIN", 19.00m)]),
            Remark: "审计详情测试单",
            MemberName: null));

        var detail = await query.GetDetailAsync(checkout.OrderNo);
        Assert.NotNull(detail);
        Assert.Equal("审计详情测试单", detail!.Header.Remark);
        Assert.Equal(19.00m, detail.Header.ScanAmount);
        Assert.Equal(0m, detail.Header.BalanceAmount);
        Assert.Equal(0m, detail.Header.CashAmount);
        Assert.Equal(7.18m, detail.Header.CostAmount); // 2 * 3.59

        var line = Assert.Single(detail.Lines);
        Assert.Equal(9.50m, line.SalePrice);
        Assert.Equal(3.59m, line.PurchasePrice);
        Assert.Equal(2m, line.Quantity);

        Assert.NotNull(detail.ScanTagLabels);
        Assert.Contains("农信扫码", detail.ScanTagLabels!);
        var pay = Assert.Single(detail.Payments);
        Assert.Equal("农信扫码", pay.PayTagLabel);

        Assert.NotNull(detail.Logs);
        var log = Assert.Single(detail.Logs!);
        Assert.Contains("收银结算成功", log.FormattedDescription);
        Assert.Contains("扫码(农信扫码)", log.FormattedDescription);
    }

    // ---------- helpers ----------

    private static long QueryScalarLong(SqliteConnection conn, string sql, params object[] values)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (values.Length >= 1)
        {
            cmd.Parameters.AddWithValue(sql.Contains("$id") ? "$id" : "$no", values[0]);
        }
        if (values.Length >= 2)
        {
            cmd.Parameters.AddWithValue("$no", values[1]);
        }
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static decimal CheckManualDiscount(string orderNo, WanxiangStorageOptions storage)
    {
        using var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT manual_discount_amount FROM sales_order WHERE order_no=$no";
        cmd.Parameters.AddWithValue("$no", orderNo);
        var raw = Convert.ToInt64(cmd.ExecuteScalar());
        return raw / 100m; // 定点整数（分）还原为 decimal
    }

    private static CartLineRequest Cart(long goodsId, string name, decimal quantity, decimal? memberPrice = null)
        => new(goodsId, name, null, $"BC-{goodsId}", quantity, memberPrice, null, true, false, null, null);

    private static async Task<long> AddProductAsync(
        GoodsManagementService goods, string barcode, string name, decimal purchase, decimal sale)
        => await goods.AddProductAsync(new CreateProductRequest(
            null, null, barcode, name, purchase, sale, null, null, null, true, false));

    private static async Task LoginAdminAsync(ServiceProvider sp)
        => await sp.GetRequiredService<AuthenticationService>().LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

    private WanxiangStorageOptions CreateStorage()
        => WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, Guid.NewGuid().ToString("N")),
            environmentName: "Testing");

    private static ServiceProvider BuildProvider(WanxiangStorageOptions storage)
    {
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
