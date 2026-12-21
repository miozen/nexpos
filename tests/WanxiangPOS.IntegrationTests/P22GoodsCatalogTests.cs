using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.Goods;
using WanxiangPOS.Application.System;
using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Domain.System;
using WanxiangPOS.Infrastructure.DependencyInjection;
using WanxiangPOS.Infrastructure.Persistence;
using Xunit;

namespace WanxiangPOS.IntegrationTests;

public sealed class P22GoodsCatalogTests : IDisposable
{
    private readonly string _tempRoot;

    public P22GoodsCatalogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_p22_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task GoodsCrud_PersistsFixedPrecision_AndEnforcesDeletionGuards()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("品牌A", "assets/a.png", null));
        var catId = await goods.AddCategoryAsync(new CreateProductCategoryRequest(0, "饮料", null));
        var productId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, catId, "6901234567890", "可乐", 2.345m, 3.456m, "瓶", "500ml", null, true, false));

        var catalog = await goods.GetCatalogAsync();
        var product = Assert.Single(catalog.Products, x => x.Id == productId);
        Assert.Equal(2.35m, product.PurchasePrice);
        Assert.Equal(3.46m, product.SalePrice);
        Assert.Equal("品牌A", product.BrandName);
        Assert.Equal("饮料", product.CategoryName);

        // 精度按定点整数落库：金额×100
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT purchase_price, sale_price FROM product WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", productId);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(235L, reader.GetInt64(0));
            Assert.Equal(346L, reader.GetInt64(1));
        }

        await goods.UpsertLevelPriceAsync(productId, new UpsertLevelPriceRequest("vip1", 9.125m, 1.005m));
        var prices = await goods.GetLevelPricesAsync(productId);
        var price = Assert.Single(prices);
        Assert.Equal("VIP1", price.LevelCode);
        Assert.Equal(9.13m, price.MemberPrice);
        Assert.Equal(1.01m, price.MemberCoupon);

        var dupBarcode = await Assert.ThrowsAsync<BusinessException>(() => goods.AddProductAsync(
            new CreateProductRequest(null, null, "6901234567890", "重复", 1m, 2m, null, null, null, true, false)));
        Assert.Equal(BizErrorCode.DuplicateBarcode, dupBarcode.ErrorCode);

        var catInUse = await Assert.ThrowsAsync<BusinessException>(() => goods.RemoveCategoryAsync(catId));
        Assert.Equal(BizErrorCode.CategoryInUse, catInUse.ErrorCode);
        var brandInUse = await Assert.ThrowsAsync<BusinessException>(() => goods.RemoveBrandAsync(brandId));
        Assert.Equal(BizErrorCode.BrandInUse, brandInUse.ErrorCode);

        await goods.RemoveProductAsync(productId);
        await goods.RemoveCategoryAsync(catId);
        await goods.RemoveBrandAsync(brandId);
        Assert.Empty((await goods.GetCatalogAsync()).Products);
    }

    [Fact]
    public async Task GoodsPermissions_AreEnforcedInApplicationLayer()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        var roles = sp.GetRequiredService<RoleManagementService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var current = sp.GetRequiredService<CurrentUserSession>();

        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var roleId = await roles.CreateRoleAsync("GOODS_VIEWER", "商品查看员", null);
        await roles.SetRolePermissionsAsync(roleId, [PermissionCatalog.GoodsView]);
        await users.CreateUserAsync(new CreateUserRequest("viewer01", "商品查看员", "Viewer@12345", [roleId]));
        auth.Logout();

        await auth.LoginAsync("viewer01", "Viewer@12345");
        Assert.True(current.HasPermission(PermissionCatalog.GoodsView));
        Assert.False(current.HasPermission(PermissionCatalog.GoodsEdit));
        Assert.NotNull(await goods.GetCatalogAsync());

        var forbidden = await Assert.ThrowsAsync<BusinessException>(() =>
            goods.AddBrandAsync(new CreateProductBrandRequest("禁添品牌", null, null)));
        Assert.Equal(BizErrorCode.Forbidden, forbidden.ErrorCode);
        auth.Logout();
    }

    [Fact]
    public async Task LevelPriceCouponEffective_FollowsProductBrandPricingPolicy()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        var productId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, null, "111", "商品", 1m, 2m, null, null, null, true, false));
        await goods.UpsertLevelPriceAsync(productId, new UpsertLevelPriceRequest("VIP", 1.5m, 2m));

        var before = Assert.Single(await goods.GetLevelPricesAsync(productId));
        Assert.False(before.CouponEffective);

        // 旧版 sys_brand_config 按品牌ID绑定：券双轨开关归属商品品牌，而非门店品牌配置。
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(true, "VIP"));
        var after = Assert.Single(await goods.GetLevelPricesAsync(productId));
        Assert.True(after.CouponEffective);
    }

    [Fact]
    public async Task BrandPriceMatrix_OpenLevelsDriveContext_AndMatrixWritesClampCoupon()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();

        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY_HG", "绿叶黄金", 1, true));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("LY_VIP", "绿叶贵宾", 2, true));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY_TS", "宛伊体验", 1, true));

        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("绿叶", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(true, " ly_hg, LY_VIP "));

        var context = await goods.GetPriceMatrixContextAsync(brandId, null);
        Assert.True(context.CouponEnabled);
        Assert.Equal(new[] { "LY_HG", "LY_VIP" }, context.OpenLevels.Select(x => x.LevelCode));
        Assert.Empty(context.ExistingPrices);

        var productId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, null, "M1", "矩阵商品", 5m, 10m, null, null, null, true, false,
            new List<LevelPriceInput>
            {
                new("LY_HG", 7m, 5m),
                new("LY_VIP", 8m, 20m) // 券额超过售价，应被钳制为售价 10
            }));

        var prices = await goods.GetLevelPricesAsync(productId);
        Assert.Equal(2, prices.Count);
        Assert.Equal(5m, prices.Single(x => x.LevelCode == "LY_HG").MemberCoupon);
        Assert.Equal(10m, prices.Single(x => x.LevelCode == "LY_VIP").MemberCoupon);
        Assert.All(prices, x => Assert.True(x.CouponEffective));

        var editContext = await goods.GetPriceMatrixContextAsync(brandId, productId);
        Assert.Equal(2, editContext.ExistingPrices.Count);
        Assert.Equal(7m, editContext.ExistingPrices["LY_HG"].MemberPrice);

        await goods.UpdateProductAsync(productId, new UpdateProductRequest(
            brandId, null, "M1", "矩阵商品", 5m, 10m, null, null, null, true, false, "SALE",
            new List<LevelPriceInput> { new("LY_HG", 6m, 2m) }));
        var updated = await goods.GetLevelPricesAsync(productId);
        var only = Assert.Single(updated);
        Assert.Equal("LY_HG", only.LevelCode);
        Assert.Equal(6m, only.MemberPrice);
        Assert.Equal(2m, only.MemberCoupon);

        // 提交非品牌开放等级必须被拒绝，防止绕过矩阵上下文写入脏数据。
        var notOpen = await Assert.ThrowsAsync<BusinessException>(() => goods.UpdateProductAsync(productId,
            new UpdateProductRequest(
                brandId, null, "M1", "矩阵商品", 5m, 10m, null, null, null, true, false, "SALE",
                new List<LevelPriceInput> { new("WY_TS", 1m, 0m) })));
        Assert.Equal(BizErrorCode.ValidationFailed, notOpen.ErrorCode);
    }

    [Fact]
    public async Task NonCouponBrand_ZeroesMatrixCoupon()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();

        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY_TS", "宛伊体验", 1, true));
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("宛伊", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "WY_TS"));

        var productId = await goods.AddProductAsync(new CreateProductRequest(
            brandId, null, "N1", "非双轨商品", 2m, 6m, null, null, null, true, false,
            new List<LevelPriceInput> { new("WY_TS", 3m, 9m) }));

        var price = Assert.Single(await goods.GetLevelPricesAsync(productId));
        Assert.Equal(3m, price.MemberPrice);
        Assert.Equal(0m, price.MemberCoupon);
        Assert.False(price.CouponEffective);
    }

    [Fact]
    public async Task MemberLevelDictionary_DeletionGuardsAndPermissions()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();

        var levelId = await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("WY_TS", "宛伊体验", 1, true));
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("宛伊", null, null));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "WY_TS"));

        var openByBrand = await Assert.ThrowsAsync<BusinessException>(() => goods.RemoveMemberLevelAsync(levelId));
        Assert.Equal(BizErrorCode.ValidationFailed, openByBrand.ErrorCode);

        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, null));
        await goods.RemoveMemberLevelAsync(levelId);
        Assert.DoesNotContain(await goods.ListMemberLevelsAsync(), x => x.LevelCode == "WY_TS");

        var secondId = await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("AM_VIP", "艾美贵宾", 2, true));
        await goods.SetBrandPricingAsync(brandId, new SetBrandPricingRequest(false, "AM_VIP"));
        await goods.AddProductAsync(new CreateProductRequest(
            brandId, null, "L1", "等级引用商品", 1m, 4m, null, null, null, true, false,
            new List<LevelPriceInput> { new("AM_VIP", 2m, 0m) }));
        var usedByPrice = await Assert.ThrowsAsync<BusinessException>(() => goods.RemoveMemberLevelAsync(secondId));
        Assert.Equal(BizErrorCode.ValidationFailed, usedByPrice.ErrorCode);

        // 只读角色可查看等级字典，但不能维护。
        var roles = sp.GetRequiredService<RoleManagementService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var viewerRole = await roles.CreateRoleAsync("LEVEL_VIEWER", "等级查看员", null);
        await roles.SetRolePermissionsAsync(viewerRole, [PermissionCatalog.GoodsView]);
        await users.CreateUserAsync(new CreateUserRequest("levelviewer", "等级查看员", "Viewer@12345", [viewerRole]));
        auth.Logout();
        await auth.LoginAsync("levelviewer", "Viewer@12345");
        Assert.NotEmpty(await goods.ListMemberLevelsAsync());
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() =>
            goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("XX", "越权", 0, true)));
        Assert.Equal(BizErrorCode.Forbidden, forbidden.ErrorCode);
        auth.Logout();
    }

    [Fact]
    public async Task UpgradeFromP21Database_AppliesP22Migration_AndKeepsIdentity()
    {
        var storage = CreateStorage();
        storage.EnsureDirectoriesExist();

        await using (var sp0 = BuildProvider(storage))
        {
            var factory = sp0.GetRequiredService<IDbContextFactory<WanxiangDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.MigrateAsync("20261130110000_P21IdentityAndStoreConfig");
        }

        await using var sp = BuildProvider(storage);
        var summary = await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        Assert.Equal("20261203083000_P3MemberCouponOrderRef", summary.DatabaseInit.CurrentMigration);
        Assert.True(summary.DatabaseInit.WasExistingDatabaseMigrated);
        // 显式迁移到 P2.1 结构时只建表、未写入 admin 数据行，因此启动时补建管理员属预期行为
        Assert.True(summary.IdentityBootstrap.AdminUserCreated);

        var auth = sp.GetRequiredService<AuthenticationService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var goods = sp.GetRequiredService<GoodsManagementService>();
        Assert.NotNull(await goods.GetCatalogAsync());

        // 新增商品图片/视频等媒体路径应落在独立数据目录的 assets 下
        Assert.True(Directory.Exists(storage.AssetsDirectory));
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
