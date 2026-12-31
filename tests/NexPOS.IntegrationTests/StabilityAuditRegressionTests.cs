using System.IO;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.CloudSync;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// 稳定性与防崩溃专项审计回归测试（覆盖 STAB-06 / 07 / 11 / 13 / 14 / 15 / 16 / 18 / 19 / 22）。
/// </summary>
public sealed class StabilityAuditRegressionTests : IDisposable
{
    private readonly List<string> _tempRoots = [];

    private WanxiangStorageOptions CreateStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wx_stab_reg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return WanxiangStorageOptions.Resolve(explicitDataDir: Path.Combine(root, "data"), environmentName: "Testing");
    }

    private static ServiceProvider BuildProvider(WanxiangStorageOptions storage, ICloudMemberSyncPublisher? publisher = null)
    {
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        if (publisher is not null)
        {
            services.AddSingleton(publisher);
        }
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
    public async Task Stab06_TargetPromotionPersistsTrackedLevel_AndNeverDowngradesHighTier()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();

        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP1", "银卡", 1, true));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP2", "金卡", 2, true));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("SVIP", "黑卡", 10, true));

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("测试品牌", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "VIP1,VIP2,SVIP"));
        var brandKey = brandId.ToString();

        var vip1TierId = await assets.SaveBenefitTierAsync(new SaveBenefitTierRequest(
            null, brandId, BrandBenefitTier.TypeTarget, "升银卡", 0m, 500m, 0m, "VIP1", true, 1, null));
        var vip2TierId = await assets.SaveBenefitTierAsync(new SaveBenefitTierRequest(
            null, brandId, BrandBenefitTier.TypeTarget, "升金卡", 0m, 1000m, 0m, "VIP2", true, 2, null));

        // 1. 已有低阶品牌等级 VIP1 -> 达标 VIP2 必须真正落库（此前因 AsNoTracking 被静默丢弃）
        var m1 = await members.UpsertAsync(new MemberUpsertRequest(
            null, "升级会员", "MEMBER", "13800138001", null, null, null, null, 0m, null,
            new Dictionary<string, string> { [brandKey] = "VIP1" }));
        await assets.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            m1, brandId, vip2TierId, "升金卡", 1000m, "VIP2", "初始即达标", null, InitialProgress: 1000m));

        var m1After = await members.GetDetailAsync(m1);
        Assert.NotNull(m1After);
        Assert.Equal("VIP2", m1After!.BrandLevels[brandKey]);

        // 2. 已有高阶 SVIP（SortOrder=10，无 TARGET 档位）完成低阶 VIP1（TargetAmount=500，SortOrder=1）计划时严禁被降级！
        var m2 = await members.UpsertAsync(new MemberUpsertRequest(
            null, "黑卡会员", "MEMBER", "13800138002", null, null, null, null, 0m, null,
            new Dictionary<string, string> { [brandKey] = "SVIP" }));
        await assets.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            m2, brandId, vip1TierId, "升银卡", 500m, "VIP1", "低阶计划", null, InitialProgress: 500m));

        var m2After = await members.GetDetailAsync(m2);
        Assert.NotNull(m2After);
        Assert.Equal("SVIP", m2After!.BrandLevels[brandKey]);
    }

    [Fact]
    public async Task Stab07_OperatingProfitReport_DoesNotCrashAfterCategoryRename()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var ledger = sp.GetRequiredService<OperatingLedgerService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        var catId = await ledger.SaveCategoryAsync(new SaveOperatingCategoryRequest(
            null, "房租物业", OperatingCategory.DirectionExpense, true, 10, true));

        await ledger.SaveEntryAsync(new SaveOperatingEntryRequest(
            null, DateTime.Today, OperatingCategory.DirectionExpense, catId, 3000m, "BANK", "上半月房租", null));

        // 改名后再记一笔，此前 BuildOperatingCategoryRows 按 (CategoryId, CategoryName) 分组会导致 ToDictionary 重复键崩溃
        await ledger.SaveCategoryAsync(new SaveOperatingCategoryRequest(
            catId, "房租水电", OperatingCategory.DirectionExpense, true, 10, true));

        await ledger.SaveEntryAsync(new SaveOperatingEntryRequest(
            null, DateTime.Today, OperatingCategory.DirectionExpense, catId, 500m, "BANK", "电费", null));

        var report = await finance.GetOperatingProfitReportAsync(DateTime.Today, DateTime.Today);
        var row = Assert.Single(report.ExpenseCategories, x => x.CategoryId == catId);
        Assert.Equal(3500m, row.CurrentAmount);
        Assert.Equal("房租水电", row.CategoryName);
    }

    [Fact]
    public async Task Stab13_GreenLeafCheckout_DoesNotDoubleDeductCouponInTargetAndDeposit()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();
        var cashier = sp.GetRequiredService<PosCashierService>();

        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP1", "银卡", 1, true));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP2", "金卡", 2, true));
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(true, "VIP1,VIP2"));
        var catId = await goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "护肤", null));
        var prodId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, catId, "GL-STAB13", "绿叶面霜", 20m, 100m, "瓶", null, null, true, false,
            [new LevelPriceInput("VIP1", 40m, 60m)]));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(prodId, 20, 20m)], "初始入库"));

        var memberId = await members.UpsertAsync(new MemberUpsertRequest(
            null, "绿叶客户", "MEMBER", "13800138013", null, null, null, null, 0m, null,
            new Dictionary<string, string> { [brandId.ToString()] = "VIP1" }));
        await assets.RechargeAsync(new MemberRechargeRequest(memberId, "COUPON", 200m, 0m, 0m, null, 0, "充会员券"));

        var planId = await assets.CreateTargetPlanAsync(new CreateTargetPlanRequest(
            memberId, brandId, null, "升金卡", 500m, "VIP2", "开卡计划", null));

        // 购买 1 件绿叶面霜（吊牌 100，会员价 40，用券 60）并勾选升级计划
        var trialReq = new TrialRequest(
            [new CartLineRequest(prodId, "绿叶面霜", brandId, "GL-STAB13", 1m, 40m, 60m, true, false, catId, "护肤")],
            memberId, 0, null, 0m, false, [new PaymentRequest(PaymentMethod.Cash, null, 40m)]);
        await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-STAB13-TARGET", trialReq, null, "绿叶客户", SelectedTargetPlanIds: [planId]));

        var overview = await assets.GetMemberWorkspaceOverviewAsync(memberId);
        var plan = Assert.Single(overview.TargetPlans, p => p.Id == planId);
        // 此前 40 - 60 = 0；修复后必须按会员实付 40 计入！
        Assert.Equal(40m, plan.CurrentAmount);

        // 办理 1 件寄存（同样 吊牌 100，会员价 40，用券 60）
        await cashier.CheckoutDeferredQuantityAsync(new CheckoutRequest(
            "QDP-STAB13-DEP", trialReq, "绿叶寄存", "绿叶客户"));
        var afterDep = await assets.GetMemberWorkspaceOverviewAsync(memberId);
        var qtyRight = Assert.Single(afterDep.QuantityRights);
        Assert.Equal(40m, qtyRight.PayAmount);
    }

    [Fact]
    public async Task Stab14_SingleItemAmountPickupWithBalanceMakeup_DeductsAndRefundsSymmetrically()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("护理", null, null));
        var catId = await goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "护理类", null));
        var prodId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, catId, "AM-STAB14", "护发素", 30m, 150m, "瓶", null, null, true, false, null));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(prodId, 10, 30m)], "初始入库"));

        var memberId = await members.UpsertAsync(new MemberUpsertRequest(
            null, "补差会员", "MEMBER", "13800138014", null, null, null, null, 0m, null, null));
        await assets.RechargeAsync(new MemberRechargeRequest(memberId, "BALANCE", 200m, 0m, 200m, null, 0, "现金充值"));

        var rightId = await assets.PurchaseAmountRightAsync(new PurchaseAmountRightRequest(
            memberId, brandId, null, "100元权益包", 100m, 80m, 80m, "AR-STAB14", "购包", null,
            [new PaymentRequest(PaymentMethod.Cash, null, 80m)]));

        // 提货商品金额 150，权益抵 100，余额补差 50 -> 余额应从 200 扣为 150
        var pickup = await assets.PickupAmountRightAsync(new PickupAmountRightRequest(
            rightId, prodId, 1m, 150m, PaymentMethod.Balance, "余额补差测试", null));
        Assert.Equal(150m, (await members.GetDetailAsync(memberId))!.Balance);

        // 退回该提货单 -> 余额精确恢复为 200（绝不凭空造出 250）
        await assets.RefundAmountPickupAsync(pickup.Id, "退回测试");
        Assert.Equal(200m, (await members.GetDetailAsync(memberId))!.Balance);
    }

    [Fact]
    public async Task Stab11_CloudSyncMissingMemberDegradesToTombstoneAndAcknowledgesCleanly()
    {
        var storage = CreateStorage();
        var fakePublisher = new FakeCloudSyncPublisher();
        await using var sp = BuildProvider(storage, fakePublisher);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var sync = sp.GetRequiredService<MemberCloudSyncService>();
        var secret = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("nexpos-signing-secret-32-bytes!!"));
        await sync.SaveConfigAsync(new SaveMemberCloudSyncConfigRequest(
            Endpoint: "https://sync.nexpos.example/internal/v1/member-snapshots:batch",
            StoreId: "store-01",
            SigningSecretBase64: secret,
            SearchHmacSecretBase64: secret,
            Enabled: true));

        // 人工写入一条指向物理不存在会员（MemberId=999999）的 UPSERT Outbox
        var writeCoord = sp.GetRequiredService<IWriteCoordinator>();
        var factory = sp.GetRequiredService<IPersistenceSessionFactory>();
        await writeCoord.ExecuteWriteAsync(async ct =>
        {
            await using var db = await factory.CreateSessionAsync(ct);
            await db.MarkCloudSyncOutboxAsync(999999L, CloudMemberSyncOutbox.OpUpsert, DateTime.UtcNow.AddMinutes(-1), ct);
            await db.SaveChangesAsync(ct);
        });

        var dispatched = await sync.DispatchNowAsync();
        Assert.Equal(1, dispatched);
        Assert.Single(fakePublisher.PublishedItems);
        Assert.Equal(CloudMemberSyncOutbox.OpTombstone, fakePublisher.PublishedItems[0].Outbox.Operation);

        // 必须已被确认（Pending=0, Processing=0），绝不陷入死循环
        var status = await sync.GetStatusAsync();
        Assert.Equal(0, status.Pending);
        Assert.Equal(0, status.Processing);
        Assert.Equal(0, status.Failed);
        Assert.Equal(1, status.Sent);
    }

    [Fact]
    public async Task Stab15_16_18_19_22_ImportDuplicates_DeleteGuard_GuestVoucher_MergedRefund_AndCorruptBackup()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var members = sp.GetRequiredService<MemberManagementService>();
        var cashier = sp.GetRequiredService<PosCashierService>();
        var refund = sp.GetRequiredService<OrderRefundService>();
        var assets = sp.GetRequiredService<MemberAssetBenefitService>();
        var backup = sp.GetRequiredService<IBackupService>();

        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("VIP1", "银卡", 1, true));
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("百货", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "VIP1"));
        var catId = await goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "百货类", null));

        // STAB-15: 同文件重复条码含等级价导入不崩
        var impRes = await goods.ImportGoodsAsync([
            new GoodsImportRow("DUP-BAR-1", "水杯", "百货", "百货类", "个", null, 10m, 25m, "销售中", true, null,
                new Dictionary<string, (decimal, decimal)> { ["VIP1"] = (20m, 0m) }),
            new GoodsImportRow("DUP-BAR-1", "水杯升级", "百货", "百货类", "个", null, 12m, 28m, "销售中", true, null,
                new Dictionary<string, (decimal, decimal)> { ["VIP1"] = (22m, 0m) })
        ]);
        Assert.Equal(1, impRes.CreatedCount);
        Assert.Equal(1, impRes.UpdatedCount);

        // STAB-15: 同文件重复手机号含品牌等级导入不崩
        var msg = await members.ImportMembersAsync([
            new MemberImportRow("重复客", "13800138015", 50m, 0m, 0, new Dictionary<string, string> { [brandId.ToString()] = "银卡" }),
            new MemberImportRow("重复客", "13800138015", 30m, 0m, 0, new Dictionary<string, string> { [brandId.ToString()] = "银卡" })
        ]);
        Assert.Contains("新增 1 位", msg);

        var prod = (await goods.GetCatalogAsync()).Products.Single(p => p.Barcode == "DUP-BAR-1");
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(prod.Id, 10, 12m)], "入库"));

        // STAB-18: 散客不得使用满减券
        await Assert.ThrowsAsync<BusinessException>(() => cashier.TrialAsync(new TrialRequest(
            [new CartLineRequest(prod.Id, prod.Name, brandId, prod.Barcode, 1m, 28m, 0m, true, false, catId, "百货类")],
            MemberId: null, VoucherCount: 1, VoucherRule: new VoucherRuleRequest(10m, 5m), ManualDeduct: 0m, WaiveCoupon: false, Payments: null)));

        // STAB-19: 合并会员后退回来源会员历史订单 -> 余额退回存活目标会员
        var srcMember = await members.UpsertAsync(new MemberUpsertRequest(null, "旧账号", "MEMBER", "13800138019", null, null, null, null, 0m, null, null));
        var dstMember = await members.UpsertAsync(new MemberUpsertRequest(null, "主账号", "MEMBER", "13800138020", null, null, null, null, 0m, null, null));
        await assets.RechargeAsync(new MemberRechargeRequest(srcMember, "BALANCE", 100m, 0m, 100m, null, 0, "现金充值"));

        var buyRes = await cashier.CheckoutAsync(new CheckoutRequest(
            "REQ-STAB19-BUY",
            new TrialRequest(
                [new CartLineRequest(prod.Id, prod.Name, brandId, prod.Barcode, 1m, 28m, 0m, true, false, catId, "百货类")],
                srcMember, 0, null, 0m, false, [new PaymentRequest(PaymentMethod.Balance, null, 28m)]),
            null, "旧账号"));

        // STAB-16: 已产生销售订单的商品禁止硬删除
        var delEx = await Assert.ThrowsAsync<BusinessException>(() => goods.RemoveProductAsync(prod.Id));
        Assert.Equal(BizErrorCode.GoodInUse, delEx.ErrorCode);

        // 将旧账号合并至主账号（旧账号余额 72 转入主账号）
        await members.MergeAsync(new MemberMergeCommand("MERGE-STAB19", srcMember, dstMember, "重复建档合并"));
        Assert.Equal(72m, (await members.GetDetailAsync(dstMember))!.Balance);

        // 退款旧账号历史订单 -> 28 元余额必须退入存活的 dstMember（72 + 28 = 100）
        await refund.RefundAsync(new RefundRequest(buyRes.OrderNo, "RFD-STAB19", true, null, "合并后退单"));
        Assert.Equal(100m, (await members.GetDetailAsync(dstMember))!.Balance);

        // STAB-16: 商品下架后禁止结账
        await goods.UpdateProductAsync(prod.Id, new UpdateProductRequest(
            brandId, catId, prod.Barcode, prod.Name, 12m, 28m, "个", null, null, true, false, Product.StatusUnShelve));
        await Assert.ThrowsAsync<BusinessException>(() => cashier.TrialAsync(new TrialRequest(
            [new CartLineRequest(prod.Id, prod.Name, brandId, prod.Barcode, 1m, 28m, 0m, true, false, catId, "百货类")],
            null, 0, null, 0m, false, null)));

        // STAB-22: 含损坏 manifest.json 的 ZIP 校验返回 IsValid=false 而不抛未捕获 JsonException
        var corruptZip = Path.Combine(_tempRoots[0], "corrupt-manifest.zip");
        using (var zip = ZipFile.Open(corruptZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("manifest.json");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{ this is not valid json");
        }
        var verify = await backup.VerifyBackupAsync(corruptZip);
        Assert.False(verify.IsValid);
        Assert.Contains("manifest.json", verify.FailureReason ?? string.Empty);
    }

    private sealed class FakeCloudSyncPublisher : ICloudMemberSyncPublisher
    {
        public List<CloudSyncItem> PublishedItems { get; } = [];

        public Task PublishAsync(CloudMemberSyncConfig config, IReadOnlyList<CloudSyncItem> items, CancellationToken ct = default)
        {
            PublishedItems.AddRange(items);
            return Task.CompletedTask;
        }

        public Task TestConnectionAsync(CloudMemberSyncConfig config, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
