using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using NexPOS.Infrastructure.Persistence;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class P23InventoryTests : IDisposable
{
    private readonly string _tempRoot;

    public P23InventoryTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_p23_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Inbound_UsesWmaWritesDocAndLog_AndPersistsFixedPrecision()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var productId = await AddProductAsync(goods, "RK-1", "加权商品", 8m, 18m);

        await inventory.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(productId, 2, 10m)], "首批"));
        await inventory.InboundAsync(new CreateInboundRequest(
            [new InventoryLineInput(productId, 3, 13m)], "补货"));

        var logs = await inventory.QueryStockLogsAsync(new StockLogQuery(Barcode: "RK-1"));
        Assert.Equal(2, logs.Count);
        Assert.All(logs, x => Assert.Equal("INBOUND", x.Type));
        Assert.Equal(13m, logs.Single(x => x.ImpactAmount == 39m).CostPriceSnapshot);
        Assert.Equal(39m, logs.Single(x => x.ImpactAmount == 39m).ImpactAmount);

        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT stock, avg_cost_price, last_purchase_price FROM product WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", productId);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(5000L, reader.GetInt64(0));
            Assert.Equal(1180L, reader.GetInt64(1));
            Assert.Equal(1300L, reader.GetInt64(2));
        }
    }

    [Fact]
    public async Task Check_UsesLegacyIntTruncationAndKeepsAverageCost()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var productId = await AddProductAsync(goods, "PD-1", "盘点商品", 8m, 18m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 5, 10m)], null));

        await inventory.CheckAsync(new CreateCheckRequest([new InventoryLineInput(productId, 3, 0m)], "月底盘点"));

        var logs = await inventory.QueryStockLogsAsync(new StockLogQuery(Barcode: "PD-1", Type: "CHECK"));
        var check = Assert.Single(logs);
        Assert.Equal("CHECK", check.Type);
        // 旧版 (int)(3 - 5) = -2；明细 qty 为 int，按 D-024 忠实复刻，不改为小数。
        Assert.Equal(-2m, check.Quantity);
        Assert.Equal(3m, check.AfterQuantity);
        Assert.Equal(10m, check.CostPriceSnapshot);
        Assert.Equal(-20m, check.ImpactAmount);

        var docs = await inventory.QueryInventoryDocsAsync();
        Assert.Contains(docs, x => x.DocType == "CHECK" && x.TotalQty == 2 && x.TotalAmount == -20m);
    }

    [Fact]
    public async Task Outbound_CasPreventsNegativeStock()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var productId = await AddProductAsync(goods, "BS-1", "报损商品", 8m, 18m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 2, 10m)], null));

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            inventory.OutboundAsync(new CreateOutboundRequest([new InventoryLineInput(productId, 3, 10m)], "鼠咬")));
        Assert.Equal("当前库存不足，无法报损！", error.Message);

        await inventory.OutboundAsync(new CreateOutboundRequest([new InventoryLineInput(productId, 2, 10m)], "鼠咬"));
        var log = Assert.Single(await inventory.QueryStockLogsAsync(new StockLogQuery(Barcode: "BS-1", Type: "OUTBOUND")));
        Assert.Equal("OUTBOUND", log.Type);
        Assert.Equal(-2m, log.Quantity);
        Assert.Equal(0m, log.AfterQuantity);
        Assert.Equal(-20m, log.ImpactAmount);

        var noReason = await Assert.ThrowsAsync<BusinessException>(() =>
            inventory.OutboundAsync(new CreateOutboundRequest([new InventoryLineInput(productId, 1, 10m)], "  ")));
        Assert.Equal("请务必填写报损原因（如：过期），方便日后查账", noReason.Message);
    }

    [Fact]
    public async Task ManualAdjust_WritesManualLog_WithCostSnapshotAndImpact()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var productId = await AddProductAsync(goods, "SG-1", "手工商品", 8m, 18m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 5, 10m)], null));

        await inventory.ManualAdjustAsync(new ManualAdjustRequest(productId, 7.5m, "供应商赠品"));

        var log = Assert.Single(await inventory.QueryStockLogsAsync(new StockLogQuery(Barcode: "SG-1", Type: "MANUAL")));
        Assert.Equal("MANUAL", log.Type);
        Assert.Equal(2.5m, log.Quantity);
        Assert.Equal(7m, log.AfterQuantity);
        Assert.Equal(10m, log.CostPriceSnapshot);
        Assert.Equal(25m, log.ImpactAmount);
    }

    [Fact]
    public async Task StockLogQuery_HasNoPermissionCheck_ByLegacyBehavior()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var roles = sp.GetRequiredService<RoleManagementService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var auth = sp.GetRequiredService<AuthenticationService>();
        var productId = await AddProductAsync(goods, "LOG-1", "流水商品", 8m, 18m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 1, 10m)], null));

        var roleId = await roles.CreateRoleAsync("NO_GOODS", "无进销存权限", null);
        await roles.SetRolePermissionsAsync(roleId, [PermissionCatalog.StoreView]);
        await users.CreateUserAsync(new CreateUserRequest("noperm", "无权限", "Viewer@12345", [roleId]));
        auth.Logout();
        await auth.LoginAsync("noperm", "Viewer@12345");

        Assert.NotEmpty(await inventory.QueryStockLogsAsync(new StockLogQuery()));
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() =>
            inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 1, 10m)], null)));
        Assert.Equal(BizErrorCode.Forbidden, forbidden.ErrorCode);
    }

    [Fact]
    public async Task StockAnalysis_UsesLegacyFormulaAndIntTruncation()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var productId = await AddProductAsync(goods, "AN-1", "报表商品", 10m, 18m);
        var now = DateTime.UtcNow;
        await WriteLogAsync(sp, productId, "AN-1", "INBOUND", 5m, now);
        await WriteLogAsync(sp, productId, "AN-1", "RETURN", 2m, now);
        await WriteLogAsync(sp, productId, "AN-1", "SALE", -3m, now);
        await WriteLogAsync(sp, productId, "AN-1", "SCRAP", -1m, now);
        await WriteLogAsync(sp, productId, "AN-1", "CHECK", -2m, now);
        await WriteLogAsync(sp, productId, "AN-1", "OUTBOUND", -4m, now);

        var report = await inventory.GetStockAnalysisReportAsync(new StockAnalysisQuery(
            DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), "AN-1"));
        var row = Assert.Single(report.Rows);
        Assert.Equal(5, row.InboundQty);
        Assert.Equal(2, row.ReturnQty);
        Assert.Equal(3, row.SaleQty);
        // D-042 / DEF-010: OUTBOUND 与 SCRAP 统一计入报损出库（1 + 4 = 5），与财务净损益口径对齐
        Assert.Equal(5, row.ScrapQty);
        Assert.Equal(-2, row.CheckQty);
        Assert.Equal(-3, row.NetChangeQty);
        Assert.Equal(10m, row.PurchasePrice);
        Assert.Equal(70m, row.LossAmount);
        Assert.Equal(70m, report.TotalLossAmount);
    }

    [Fact]
    public async Task TurnoverWarnings_ApplyLegacyThresholdsAndPersistSnapshotTrend()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        var replenishId = await AddProductAsync(goods, "TR-1", "补货商品", 8m, 18m);
        var deadId = await AddProductAsync(goods, "TR-2", "积压商品", 8m, 18m);
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(replenishId, 1, 8m)], null));
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(deadId, 20, 8m)], null));
        var now = DateTime.UtcNow;
        for (var i = 0; i < 30; i++)
        {
            await WriteLogAsync(sp, replenishId, "TR-1", "SALE", -1m, now);
        }
        await WriteLogAsync(sp, deadId, "TR-2", "SALE", -1m, now.AddDays(-100));

        var warnings = await inventory.GetTurnoverWarningsAsync();
        Assert.Contains(warnings.Replenish, x => x.GoodsId == replenishId && x.SuggestedQty >= 13m);
        Assert.Contains(warnings.DeadStock, x => x.GoodsId == deadId && x.DeadDays >= 60);

        var trend = await inventory.GetWarningTrendAsync();
        Assert.Equal(30, trend.Dates.Count);
        Assert.Equal(warnings.Replenish.Count, trend.ReplenishCounts[^1]);
        Assert.Equal(warnings.DeadStock.Count, trend.DeadStockCounts[^1]);
    }

    [Fact]
    public async Task UpgradeFromP22Database_AppliesP23MigrationAndKeepsGoods()
    {
        var storage = CreateStorage();
        storage.EnsureDirectoriesExist();
        await using (var sp0 = BuildProvider(storage))
        {
            var factory = sp0.GetRequiredService<IDbContextFactory<WanxiangDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.MigrateAsync("20261201004809_P22BrandPriceMatrix");
        }

        await using var sp = BuildProvider(storage);
        var summary = await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        Assert.Equal("20261230100000_FinanceOperatingLedger", summary.DatabaseInit.CurrentMigration);
        Assert.True(summary.DatabaseInit.WasExistingDatabaseMigrated);
        await LoginAdminAsync(sp);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var productId = await AddProductAsync(goods, "UP-1", "升级保留商品", 4m, 9m);
        var inventory = sp.GetRequiredService<InventoryManagementService>();
        await inventory.InboundAsync(new CreateInboundRequest([new InventoryLineInput(productId, 3, 4m)], null));
        Assert.Equal(3m, (await goods.GetCatalogAsync()).Products.Single(x => x.Id == productId).Stock);
    }

    private static async Task LoginAdminAsync(ServiceProvider sp)
        => await sp.GetRequiredService<AuthenticationService>().LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

    private static async Task<long> AddProductAsync(GoodsManagementService goods, string barcode, string name, decimal purchase, decimal sale)
        => await goods.AddProductAsync(new CreateProductRequest(null, null, barcode, name, purchase, sale,
            "件", null, null, true, false));

    private static async Task WriteLogAsync(
        ServiceProvider sp, long goodsId, string barcode, string type, decimal quantity, DateTime createdAtUtc)
    {
        await using var session = await sp.GetRequiredService<IPersistenceSessionFactory>().CreateSessionAsync();
        await session.AddStockLogAsync(StockLog.Create(goodsId, "测试商品", barcode, type, quantity, 0m,
            $"T{type}", null, "admin", 0m, 0m, createdAtUtc));
        await session.SaveChangesAsync();
    }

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
