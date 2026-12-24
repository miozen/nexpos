using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class R38FinanceAndDashboardTests : IDisposable
{
    private readonly string _tempRoot;

    public R38FinanceAndDashboardTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r38_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task FinanceToday_ShiftHandover_ProfitAudit_Risk_AndReports_CalculateAccurately()
    {
        await using var sp = await InitAsync();
        var goodsSvc = sp.GetRequiredService<GoodsManagementService>();
        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();
        var sessionFactory = sp.GetRequiredService<IPersistenceSessionFactory>();

        var brandId = await goodsSvc.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        await goodsSvc.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY-VIP", "绿叶VIP", 1, true));
        await goodsSvc.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "LY-VIP"));
        var catId = await goodsSvc.AddCategoryAsync(new CreateProductCategoryRequest(0, "洗护", null));
        var g1 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "6909901", "盈利商品", 20m, 100m, "瓶", "", "", true, false, null));
        var g2 = await goodsSvc.AddProductAsync(new CreateProductRequest(brandId, catId, "6909902", "倒挂商品", 50m, 40m, "盒", "", "", true, false, null));

        var mId = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "财务测试会员", "MEMBER", "13800009991", "", "", "", "", 0m, "",
            new Dictionary<string, string> { [brandId.ToString()] = "LY-VIP" }));
        await assetSvc.RechargeAsync(new MemberRechargeRequest(mId, RechargeOrder.TypeBalance, 300m, RealAmount: 300m, Remark: "储值测试"));

        var nowUtc = DateTime.UtcNow;
        await using (var db = await sessionFactory.CreateSessionAsync())
        {
            // 订单 1：正常盈利单，应收 200，手工优惠 10，实收 190（微信 150 + 现金 40），成本 40
            await db.AddSalesOrderAsync(SalesOrder.Create("ORD-F1", "REQ-F1", "财务测试会员", mId, true, SalesOrder.StatusPaid,
                40m, 200m, 190m, 0m, 190m, 0m, 10m, 200m, 200m, 0m, 0m, 0m, null, nowUtc, "cashier01", nowUtc));
            await db.AddSalesOrderItemAsync(SalesOrderItem.Create("ORD-F1", g1, brandId, "6909901", "盈利商品", 100m, 95m, 20m, 100m, 0m, 2m, catId, "洗护"));
            await db.AddSalesOrderPayAsync(SalesOrderPay.Create("ORD-F1", "AGGREGATE", "微信支付", "WECHAT", 150m, 150m, 0m, nowUtc));
            await db.AddSalesOrderPayAsync(SalesOrderPay.Create("ORD-F1", "CASH", "现金", null, 40m, 40m, 0m, nowUtc));

            // 订单 2：负毛利倒挂单，实收 40，成本 50（亏损 10）
            await db.AddSalesOrderAsync(SalesOrder.Create("ORD-F2", "REQ-F2", "零售", 0, false, SalesOrder.StatusPaid,
                50m, 40m, 40m, 0m, 40m, 0m, 0m, 40m, 40m, 0m, 0m, 0m, null, nowUtc, "admin", nowUtc));
            await db.AddSalesOrderItemAsync(SalesOrderItem.Create("ORD-F2", g2, brandId, "6909902", "倒挂商品", 40m, 40m, 50m, 40m, 0m, 1m, catId, "洗护"));
            await db.AddSalesOrderPayAsync(SalesOrderPay.Create("ORD-F2", "CASH", "现金", null, 40m, 40m, 0m, nowUtc));
            await db.SaveChangesAsync();
        }

        // 1. 今日财务大屏 + 5 线趋势字段
        var today = await finance.GetFinanceTodayAsync(DateTime.Today);
        Assert.Equal(240m, today.TotalAmount);
        Assert.Equal(10m, today.ManualDiscountAmount);
        Assert.Equal(230m, today.NetIncome);
        Assert.Equal(140m, today.GrossProfit); // 230 - 90
        Assert.Equal(530m, today.ExternalIncome); // 230 销售实收 + 300 充值实收
        Assert.Equal(300m, today.TotalDebt);
        var todayPoint = today.Last7Days.Last();
        Assert.Equal(150m, todayPoint.ScanPay);
        Assert.Equal(80m, todayPoint.CashPay);
        Assert.Equal(530m, todayPoint.TotalInflow);

        // 1b. 仪表盘四周期 + 品牌销售额 + 品牌高等级会员分布矩阵
        var dashToday = await finance.GetDashboardSummaryAsync("today");
        Assert.Equal(230m, dashToday.Today.SaleCount);
        Assert.Equal(140m, dashToday.Today.Profit);
        Assert.Equal(2, dashToday.Today.OrderCount);
        Assert.Equal(1, dashToday.TotalActiveMembers);
        Assert.NotEmpty(dashToday.BrandSales);
        Assert.Equal("绿叶", dashToday.BrandSales[0].BrandName);
        var vipCell = Assert.Single(dashToday.MemberLevelMatrix, x => x.LevelCode == "LY-VIP");
        Assert.Equal("绿叶", vipCell.BrandName);
        Assert.Equal("绿叶VIP", vipCell.LevelDisplayName);
        Assert.Equal(1, vipCell.MemberCount);

        var dashTotal = await finance.GetDashboardSummaryAsync("total");
        Assert.Equal("total", dashTotal.TimeRange);
        Assert.Equal(230m, dashTotal.Total.SaleCount);

        // 1c. 销售大盘（出库件数 + 会员 vs 散客拆解）
        var overview = await finance.GetSalesOverviewAsync(DateTime.Today, DateTime.Today);
        Assert.Equal(3m, overview.TotalGoodsCount);
        var mvgToday = Assert.Single(overview.MemberVsGuestSeries);
        Assert.Equal(190m, mvgToday.MemberSales);
        Assert.Equal(40m, mvgToday.GuestSales);
        Assert.Equal(190m, mvgToday.MemberAsp);
        Assert.Equal(40m, mvgToday.GuestAsp);

        // 2. 交接班对账单（按 cashier01 过滤）
        var shift = await finance.GetShiftHandoverAsync(DateTime.Today, DateTime.Now.AddMinutes(1), "cashier01");
        Assert.Equal(1, shift.OrderCount);
        Assert.Equal(40m, shift.CashPay);
        Assert.Equal(150m, shift.ScanPay);
        Assert.Equal(190m, shift.NetIncome);
        Assert.Single(shift.ScanPayBreakdown);
        Assert.Equal("微信支付", shift.ScanPayBreakdown[0].ChannelName);

        // 3. 商品毛利排行
        var profitRank = await finance.GetProfitRankingAsync(DateTime.Today.AddDays(-7), DateTime.Today);
        Assert.Equal(2, profitRank.Count);
        Assert.Equal(g1, profitRank[0].GoodsId);
        Assert.Equal(150m, profitRank[0].TotalProfit); // 95*2 - 20*2

        // 4. 毛利快照审计（检测负毛利异常）
        var audit = await finance.GetGrossMarginAuditAsync(null, anomalyOnly: true);
        Assert.Equal(1, audit.AnomalyCount);
        Assert.Equal("ORD-F2", audit.Items[0].OrderNo);
        Assert.True(audit.Items[0].IsNegativeProfit);

        // 5. 收银风控雷达
        var risk = await finance.GetRiskRadarAsync(DateTime.Today.AddDays(-7), DateTime.Today);
        Assert.Equal(2, risk.AbnormalOrderCount); // ORD-F1 手工优惠 + ORD-F2 负毛利
        Assert.Equal(10m, risk.TotalLossAmount);
        Assert.Equal(10m, risk.TotalManualDiscount);

        // 6. 经营业绩报表 & 客流/潮汐
        var perf = await finance.GetPerformanceReportAsync(DateTime.Today.AddDays(-7), DateTime.Today, "DAILY");
        Assert.Equal(2, perf.TotalOrders);
        Assert.Equal(230m, perf.TotalNetSales);

        var traffic = await finance.GetTrafficAnalysisAsync(null);
        Assert.Equal(24, traffic.Count);
        Assert.Equal(2, traffic.Sum(x => x.TotalOrderCount));
        Assert.Equal(28m, traffic[0].SampleDays);
        Assert.Contains(traffic, x => x.Suggestion is "OUT" or "STAY");

        var tide = await finance.GetTideAnalysisAsync();
        Assert.Equal(7, tide.WeeklyBuckets.Count);
        Assert.Equal(31, tide.MonthlyBuckets.Count);
        Assert.True(tide.WeeklySampleCycles > 0);
        Assert.True(tide.MonthlySampleCycles > 0);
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
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
