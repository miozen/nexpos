using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class R37MarketingAndCouponsTests : IDisposable
{
    private readonly string _tempRoot;

    public R37MarketingAndCouponsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r37_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task CouponRule_Crud_D02Validation_AndDeleteGuard_WorkAsSpecified()
    {
        await using var sp = await InitAsync();
        var marketing = sp.GetRequiredService<MarketingCouponService>();
        var members = sp.GetRequiredService<MemberManagementService>();

        // D-02 校验：减免金额 > 门槛金额必须拒绝
        var exD02 = await Assert.ThrowsAsync<BusinessException>(() =>
            marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "非法券", 50m, 60m, 30, true, null)));
        Assert.Equal(BizErrorCode.ValidationFailed, exD02.ErrorCode);

        // 新增 & 编辑
        var ruleId = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "满100减15", 100m, 15m, 90, true, "测试规则"));
        await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(ruleId, "满100减20", 100m, 20m, 90, true, "更新规则"));

        var list = await marketing.ListCouponRulesAsync("满100减20");
        Assert.Single(list);
        Assert.Equal(20m, list[0].DiscountAmount);

        // 无引用规则允许直接删除
        var tempRuleId = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "临时未发券规则", 50m, 5m, 30, true, null));
        await marketing.DeleteCouponRuleAsync(tempRuleId);
        Assert.DoesNotContain(await marketing.ListCouponRulesAsync(), x => x.Id == tempRuleId);

        // 选项 A 删除守卫：发过券的规则禁止物理删除
        var mId = await members.UpsertAsync(new MemberUpsertRequest(null, "发券会员", "MEMBER", "13800007771", "", "", "", "", 0m, "", null));
        await marketing.BatchIssueVouchersAsync(new BatchIssueVoucherRequest([mId], ruleId, 2, "测试批量发券", "admin"));

        var exGuard = await Assert.ThrowsAsync<BusinessException>(() => marketing.DeleteCouponRuleAsync(ruleId));
        Assert.Equal(BizErrorCode.StateConflict, exGuard.ErrorCode);
    }

    [Fact]
    public async Task BatchIssueVouchers_AndGetMemberAvailableCoupons_AggregateAccurately()
    {
        await using var sp = await InitAsync();
        var marketing = sp.GetRequiredService<MarketingCouponService>();
        var members = sp.GetRequiredService<MemberManagementService>();

        var r1 = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "满100减10", 100m, 10m, 365, true, null));
        var r2 = await marketing.SaveCouponRuleAsync(new SaveCouponRuleRequest(null, "满200减30", 200m, 30m, 365, true, null));
        var m1 = await members.UpsertAsync(new MemberUpsertRequest(null, "会员甲", "MEMBER", "13800007772", "", "", "", "", 0m, "", null));
        var m2 = await members.UpsertAsync(new MemberUpsertRequest(null, "会员乙", "MEMBER", "13800007773", "", "", "", "", 0m, "", null));

        var batch1 = await marketing.BatchIssueVouchersAsync(new BatchIssueVoucherRequest([m1, m2], r1, 2, "沉睡召回", "admin"));
        Assert.Equal(2, batch1.MemberCount);
        Assert.Equal(4, batch1.TotalCouponsIssued);
        Assert.StartsWith("MI", batch1.BatchNo);

        await marketing.BatchIssueVouchersAsync(new BatchIssueVoucherRequest([m1], r2, 3, "VIP 专享", "admin"));

        // 1:1 对齐旧版 getMemberCoupons 聚合
        var m1Wallet = await marketing.GetMemberAvailableCouponsAsync(m1);
        Assert.Equal(2, m1Wallet.Count);
        Assert.Equal(2, m1Wallet.Single(x => x.RuleId == r1).OwnedCount);
        Assert.Equal(3, m1Wallet.Single(x => x.RuleId == r2).OwnedCount);

        // 核验写入了 VOUCHER / ISSUE 流水
        var logs = await members.QueryLogsAsync(new MemberLogQuery(m1, null, "VOUCHER", "ISSUE"));
        Assert.Equal(2, logs.Total);
    }

    [Fact]
    public async Task MarketingBoard_AndGoodsTrend_ExcludeFullRefunded_AndComputeNetMetrics()
    {
        await using var sp = await InitAsync();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var marketing = sp.GetRequiredService<MarketingCouponService>();
        var sessionFactory = sp.GetRequiredService<IPersistenceSessionFactory>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        var catA = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "个护美妆", null));
        var catB = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "厨卫清洁", null));
        var g1 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catA, "6907701", "洁面乳", 15m, 50m, "支", "", "", true, false, null));
        var g2 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catB, "6907702", "洗衣液", 10m, 40m, "桶", "", "", true, false, null));

        var todayUtc = DateTime.UtcNow;
        var yesterdayUtc = todayUtc.AddDays(-1);

        await using (var db = await sessionFactory.CreateSessionAsync())
        {
            // 订单 1（有效已支付）：洁面乳 3 支 (150) + 洗衣液 2 桶 (80)
            await db.AddSalesOrderAsync(SalesOrder.Create("ORD-M1", "REQ-M1", "零售", 0, false, SalesOrder.StatusPaid, 65m, 230m, 230m, 0m, 230m, 0m, 0m, 230m, 230m, 0m, 0m, 0m, null, yesterdayUtc, "admin", yesterdayUtc));
            await db.AddSalesOrderItemAsync(SalesOrderItem.Create("ORD-M1", g1, brandId, "6907701", "洁面乳", 50m, 50m, 15m, 50m, 0m, 3m, catA, "个护美妆"));
            await db.AddSalesOrderItemAsync(SalesOrderItem.Create("ORD-M1", g2, brandId, "6907702", "洗衣液", 40m, 40m, 10m, 40m, 0m, 2m, catB, "厨卫清洁"));

            // 订单 2（已全额退款，必须排除）：洁面乳 10 支
            await db.AddSalesOrderAsync(SalesOrder.Create("ORD-M2", "REQ-M2", "零售", 0, false, SalesOrder.StatusRefunded, 0m, 500m, 500m, 0m, 0m, 0m, 0m, 500m, 500m, 0m, 0m, 0m, null, todayUtc, "admin", todayUtc));
            await db.AddSalesOrderItemAsync(SalesOrderItem.Create("ORD-M2", g1, brandId, "6907701", "洁面乳", 50m, 50m, 15m, 50m, 0m, 10m, catA, "个护美妆"));
            await db.SaveChangesAsync();
        }

        var board = await marketing.GetMarketingBoardAsync(DateTime.Today.AddDays(-3), DateTime.Today);
        Assert.Equal(230m, board.TotalNetSales);
        Assert.Equal(5m, board.TotalNetQty);
        Assert.Equal(2, board.Categories.Count);
        Assert.Equal("个护美妆", board.Categories[0].CategoryName);
        Assert.Equal(150m, board.Categories[0].SalesAmount);
        Assert.Equal(g1, board.TopGoods[0].GoodsId);
        Assert.Equal(3m, board.TopGoods[0].SalesQty);

        var trend = await marketing.GetGoodsTrendAsync(DateTime.Today.AddDays(-2), DateTime.Today, [g1, g2]);
        Assert.Equal(3, trend.DateLabels.Count);
        Assert.Equal(2, trend.Series.Count);
        Assert.Equal(150m, trend.Series.Single(s => s.GoodsId == g1).DailySalesAmounts.Sum());
        Assert.Equal(80m, trend.Series.Single(s => s.GoodsId == g2).DailySalesAmounts.Sum());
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
        catch { }
    }
}
