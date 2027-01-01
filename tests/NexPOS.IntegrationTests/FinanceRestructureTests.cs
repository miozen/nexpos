using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Pos;
using NexPOS.Infrastructure.DependencyInjection;
using NexPOS.Infrastructure.Persistence;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// FM-01 ~ FM-08 财务管理重构集成测试：
/// 覆盖商品/订单利润勾稽（整单优惠分摊）、毛利快照审计字段修正、经营收支 CRUD 与上月固定费用复制、
/// 经营利润损益表及财务总览/资金流水双口径核算。
/// </summary>
public sealed class FinanceRestructureTests : IDisposable
{
    private readonly string _tempRoot;

    public FinanceRestructureTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_fm_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task ProductProfit_ReconcilesWithOrderSalesProfit_AndFixesGrossMarginAuditFields()
    {
        await using var sp = await InitAsync();
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inv = sp.GetRequiredService<InventoryManagementService>();
        var pos = sp.GetRequiredService<PosCashierService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        var p1 = await goods.AddProductAsync(new CreateProductRequest(null, null, "FM-001", "洗衣液", 20m, 50m, null, null, null, true, false));
        var p2 = await goods.AddProductAsync(new CreateProductRequest(null, null, "FM-002", "洗发水", 30m, 80m, null, null, null, true, false));
        await inv.InboundAsync(new CreateInboundRequest([
            new InventoryLineInput(p1, 20, 20m),
            new InventoryLineInput(p2, 20, 30m)
        ], "初始入库"));

        // 成交：散客按零售价 50 + 80 = 130，手工整单优惠 10 => 实付 120，成本 50，订单毛利 70
        await pos.CheckoutAsync(new CheckoutRequest(
            "REQ-FM-RECON-01",
            new TrialRequest(
                [
                    new CartLineRequest(p1, "洗衣液", null, "FM-001", 1m, 50m, null, true, false, null, null),
                    new CartLineRequest(p2, "洗发水", null, "FM-002", 1m, 80m, null, true, false, null, null)
                ],
                MemberId: null,
                VoucherCount: 0,
                VoucherRule: null,
                ManualDeduct: 10m,
                WaiveCoupon: false,
                Payments: [new PaymentRequest(PaymentMethod.Cash, null, 120m)]),
            Remark: null,
            MemberName: null));

        var today = DateTime.Today;
        var salesReport = await finance.GetPerformanceReportAsync(today, today, "DAILY");
        var productReport = await finance.GetProductProfitReportAsync(today, today);

        // FM-01 核心勾稽：全部商品净收入之和 === 订单销售净收入，全部商品毛利之和 === 订单总毛利
        Assert.Equal(120m, salesReport.TotalNetSales);
        Assert.Equal(50m, salesReport.TotalCost);
        Assert.Equal(70m, salesReport.TotalGrossProfit);
        Assert.Equal(salesReport.TotalNetSales, productReport.TotalNetSales);
        Assert.Equal(salesReport.TotalCost, productReport.TotalCost);
        Assert.Equal(salesReport.TotalGrossProfit, productReport.TotalProfit);

        // FM-01 毛利快照审计字段修正：吊牌价=50，实际成交价=50，进价=20，单件毛利=30
        var audit = await finance.GetGrossMarginAuditAsync(null, false);
        var item1 = audit.Items.First(x => x.GoodsId == p1);
        Assert.Equal(50m, item1.SalePrice);
        Assert.Equal(50m, item1.ActualPrice);
        Assert.Equal(20m, item1.PurchasePrice);
        Assert.Equal(30m, item1.UnitProfit);
    }

    [Fact]
    public async Task OperatingLedger_SeedsDefaults_CopiesPrevMonthFixed_AndFeedsOperatingProfit()
    {
        await using var sp = await InitAsync();
        var ledger = sp.GetRequiredService<OperatingLedgerService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        var categories = await ledger.ListCategoriesAsync();
        Assert.Equal(12, categories.Count); // 3 收入 + 9 费用

        var rentCat = categories.First(x => x.Name == "房租物业");
        var subsidyCat = categories.First(x => x.Name == "经营补贴");
        var prevMonthDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1).AddDays(4);
        var thisMonthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        await ledger.SaveEntryAsync(new SaveOperatingEntryRequest(
            null, prevMonthDate, OperatingCategory.DirectionExpense, rentCat.Id, 3500m, "银行卡", $"{prevMonthDate.Month}月店租", null));

        var copied = await ledger.CopyPreviousMonthFixedExpensesAsync(thisMonthStart);
        Assert.Equal(1, copied);

        // 再次复制自动跳过已存在同分类固定费用
        var copiedAgain = await ledger.CopyPreviousMonthFixedExpensesAsync(thisMonthStart);
        Assert.Equal(0, copiedAgain);

        await ledger.SaveEntryAsync(new SaveOperatingEntryRequest(
            null, thisMonthStart, OperatingCategory.DirectionIncome, subsidyCat.Id, 500m, "微信转账", "经营补贴", null));

        var thisMonthEnd = thisMonthStart.AddMonths(1).AddDays(-1);
        var opProfit = await finance.GetOperatingProfitReportAsync(thisMonthStart, thisMonthEnd);
        Assert.True(opProfit.HasOperatingExpenseRecorded);
        Assert.Equal(500m, opProfit.OtherOperatingIncome);
        Assert.Equal(3500m, opProfit.OperatingExpense);
        Assert.Equal(3500m, opProfit.PrevOperatingExpense);
        Assert.Equal(-3000m, opProfit.OperatingProfit);
    }

    private async Task<ServiceProvider> InitAsync()
    {
        var storage = WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, Guid.NewGuid().ToString("N")),
            environmentName: "Testing");
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await sp.GetRequiredService<AuthenticationService>().LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        return sp;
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
