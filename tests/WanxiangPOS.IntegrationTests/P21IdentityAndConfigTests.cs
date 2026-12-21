using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.System;
using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Domain.System;
using WanxiangPOS.Infrastructure.DependencyInjection;
using WanxiangPOS.Infrastructure.Persistence;
using Xunit;

namespace WanxiangPOS.IntegrationTests;

public sealed class P21IdentityAndConfigTests : IDisposable
{
    private readonly string _tempRoot;

    public P21IdentityAndConfigTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_p21_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Login_ChangePassword_LogoutAndRelogin_MaintainIdentityIsolation()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        var startup = sp.GetRequiredService<StartupRuntimeService>();
        var summary = await startup.InitializeRuntimeAsync();

        Assert.True(summary.IdentityBootstrap.AdminRoleCreated);
        Assert.True(summary.IdentityBootstrap.AdminUserCreated);
        Assert.True(summary.IdentityBootstrap.PrintConfigCreated);
        Assert.True(summary.IdentityBootstrap.BusinessStrategyCreated);

        var auth = sp.GetRequiredService<AuthenticationService>();
        var current = sp.GetRequiredService<CurrentUserSession>();

        var admin = await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        Assert.True(admin.IsAdmin);
        Assert.True(admin.MustChangePassword);
        Assert.Equal(PermissionCatalog.AllCodes.Count, admin.Permissions.Count);
        Assert.True(current.IsAuthenticated);

        var wrong = await Assert.ThrowsAsync<BusinessException>(
            () => auth.LoginAsync("admin", "Wrong@12345"));
        Assert.Equal(BizErrorCode.AuthenticationFailed, wrong.ErrorCode);

        await auth.ChangeOwnPasswordAsync(admin.Id, SystemBootstrapService.InitialAdminPassword, "NewAdmin@2026");
        auth.Logout();
        Assert.False(current.IsAuthenticated);
        Assert.Null(current.Current);

        var oldPassword = await Assert.ThrowsAsync<BusinessException>(
            () => auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword));
        Assert.Equal(BizErrorCode.AuthenticationFailed, oldPassword.ErrorCode);

        var relogin = await auth.LoginAsync("admin", "NewAdmin@2026");
        Assert.False(relogin.MustChangePassword);
        Assert.True(current.HasPermission(PermissionCatalog.UserView));
        Assert.True(current.HasPermission(PermissionCatalog.BackupCreate));

        auth.Logout();
        Assert.False(current.HasPermission(PermissionCatalog.UserView));
    }

    [Fact]
    public async Task EmployeeManagement_RejectsDuplicateIllegalInput_AndDisabledLogin()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var admin = await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

        var duplicate = await Assert.ThrowsAsync<BusinessException>(() => users.CreateUserAsync(
            new CreateUserRequest("ADMIN", "重名", "Employee@12345", [])));
        Assert.Equal(BizErrorCode.DuplicateUser, duplicate.ErrorCode);

        var illegal = await Assert.ThrowsAsync<BusinessException>(() => users.CreateUserAsync(
            new CreateUserRequest("a!", "非法账号", "Employee@12345", [])));
        Assert.Equal(BizErrorCode.ValidationFailed, illegal.ErrorCode);

        var employeeId = await users.CreateUserAsync(
            new CreateUserRequest("cashier01", "收银员", "1", []));
        Assert.True(employeeId > 0);

        var emptyPassword = await Assert.ThrowsAsync<BusinessException>(() => users.CreateUserAsync(
            new CreateUserRequest("cashier02", "收银员", string.Empty, [])));
        Assert.Equal(BizErrorCode.PasswordPolicyViolation, emptyPassword.ErrorCode);

        await users.SetUserEnabledAsync(employeeId, enabled: false);
        auth.Logout();

        var disabled = await Assert.ThrowsAsync<BusinessException>(
            () => auth.LoginAsync("cashier01", "1"));
        Assert.Equal(BizErrorCode.UserDisabled, disabled.ErrorCode);

        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        await users.SetUserEnabledAsync(employeeId, enabled: true);
        await users.ResetPasswordAsync(employeeId, "2");
        auth.Logout();

        var afterReset = await auth.LoginAsync("cashier01", "2");
        Assert.True(afterReset.MustChangePassword);
        Assert.False(afterReset.IsAdmin);
    }

    [Fact]
    public async Task RolePermissions_AreEnforcedInApplicationLayer_NotOnlyInUi()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var roles = sp.GetRequiredService<RoleManagementService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var store = sp.GetRequiredService<StoreConfigService>();
        var backup = sp.GetRequiredService<BackupOperationService>();
        var current = sp.GetRequiredService<CurrentUserSession>();

        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var roleId = await roles.CreateRoleAsync("STORE_VIEWER", "门店查看员", null);
        await roles.SetRolePermissionsAsync(roleId, [PermissionCatalog.StoreView]);
        var userId = await users.CreateUserAsync(
            new CreateUserRequest("viewer01", "门店查看员", "Viewer@12345", [roleId]));
        auth.Logout();

        await auth.LoginAsync("viewer01", "Viewer@12345");
        Assert.True(current.HasPermission(PermissionCatalog.StoreView));
        Assert.False(current.HasPermission(PermissionCatalog.UserView));
        Assert.False(current.HasPermission(PermissionCatalog.BackupCreate));

        var settings = await store.GetStoreSettingsAsync();
        Assert.Equal("store-01", settings.Store.StoreCode);

        var forbiddenUsers = await Assert.ThrowsAsync<BusinessException>(() => users.ListUsersAsync());
        Assert.Equal(BizErrorCode.Forbidden, forbiddenUsers.ErrorCode);

        var forbiddenBackup = await Assert.ThrowsAsync<BusinessException>(() => backup.CreateManualBackupAsync());
        Assert.Equal(BizErrorCode.Forbidden, forbiddenBackup.ErrorCode);

        var forbiddenRoleChange = await Assert.ThrowsAsync<BusinessException>(
            () => roles.SetRolePermissionsAsync(roleId, [PermissionCatalog.UserEdit]));
        Assert.Equal(BizErrorCode.Forbidden, forbiddenRoleChange.ErrorCode);

        auth.Logout();
    }

    [Fact]
    public async Task AdminProtection_PreventsDisablingBuiltinAdminAndEditingBuiltinRole()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var roles = sp.GetRequiredService<RoleManagementService>();
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

        var allUsers = await users.ListUsersAsync();
        var builtinAdmin = Assert.Single(allUsers, x => x.IsBuiltin);

        var disable = await Assert.ThrowsAsync<BusinessException>(
            () => users.SetUserEnabledAsync(builtinAdmin.Id, enabled: false));
        Assert.Equal(BizErrorCode.AdminProtected, disable.ErrorCode);

        var allRoles = await roles.ListRolesAsync();
        var adminRole = Assert.Single(allRoles, x => x.RoleCode == "ADMIN");

        var editPermissions = await Assert.ThrowsAsync<BusinessException>(
            () => roles.SetRolePermissionsAsync(adminRole.Id, []));
        Assert.Equal(BizErrorCode.AdminProtected, editPermissions.ErrorCode);

        var deleteRole = await Assert.ThrowsAsync<BusinessException>(() => roles.DeleteRoleAsync(adminRole.Id));
        Assert.Equal(BizErrorCode.AdminProtected, deleteRole.ErrorCode);
    }

    [Fact]
    public async Task StoreConfiguration_PersistsAcrossRestart_WithoutReinitializingIdentity()
    {
        var storage = CreateStorage();
        long adminId;
        await using (var sp1 = BuildProvider(storage))
        {
            var summary = await sp1.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
            Assert.True(summary.IdentityBootstrap.AdminUserCreated);

            var auth = sp1.GetRequiredService<AuthenticationService>();
            var admin = await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
            adminId = admin.Id;

            var store = sp1.GetRequiredService<StoreConfigService>();
            await store.UpdateStoreInfoAsync(new UpdateStoreInfoRequest(
                "万象旗舰店", "assets/logo.png", "assets/icon.ico", "旗舰门店", "0755-8888", "深圳"));
            await store.UpdatePrintConfigAsync(new UpdatePrintConfigRequest(
                "旗舰店", "0755-8888", "深圳", "欢迎光临", "谢谢惠顾", true, false));
            await store.UpdateBusinessStrategyAsync(new UpdateBusinessStrategyRequest(true, "22:30", 12, false));
            var brandId = await store.AddBrandConfigAsync(new UpsertBrandConfigRequest("BRAND-A", "品牌A", true));
            Assert.True(brandId > 0);
        }

        await using (var sp2 = BuildProvider(storage))
        {
            var summary2 = await sp2.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
            Assert.False(summary2.IdentityBootstrap.AdminRoleCreated);
            Assert.False(summary2.IdentityBootstrap.AdminUserCreated);
            Assert.False(summary2.IdentityBootstrap.PrintConfigCreated);
            Assert.False(summary2.IdentityBootstrap.BusinessStrategyCreated);

            var auth2 = sp2.GetRequiredService<AuthenticationService>();
            var relogin = await auth2.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
            Assert.Equal(adminId, relogin.Id);

            var settings = await sp2.GetRequiredService<StoreConfigService>().GetStoreSettingsAsync();
            Assert.Equal("万象旗舰店", settings.Store.StoreName);
            Assert.Equal("assets/logo.png", settings.Store.LogoPath);
            Assert.Equal("旗舰店", settings.Print.Header);
            Assert.Equal("22:30", settings.Strategy.DailyBackupTime);
            Assert.Equal(12, settings.Strategy.SnapshotRefreshMinutes);
            Assert.Contains(settings.Brands, x => x.BrandCode == "BRAND-A" && x.CouponEnabled);
        }
    }

    [Fact]
    public async Task UpgradeFromP1Database_PreservesStoreProfile_AndAppliesP21Migration()
    {
        var storage = CreateStorage();
        storage.EnsureDirectoriesExist();

        await using (var sp0 = BuildProvider(storage))
        {
            var factory = sp0.GetRequiredService<IDbContextFactory<WanxiangDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.MigrateAsync("20261130101500_InitialCreate");
        }

        var now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF");
        await using (var conn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO store_profile
                    (store_code, store_name, cash_float_amount, default_low_stock_threshold, created_at_utc, updated_at_utc)
                VALUES
                    ('store-01', '旧库门店', 12345, 4321, $now, $now);
                """;
            var param = cmd.CreateParameter();
            param.ParameterName = "$now";
            param.Value = now;
            cmd.Parameters.Add(param);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var sp = BuildProvider(storage);
        var summary = await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        Assert.Equal("20261203083000_P3MemberCouponOrderRef", summary.DatabaseInit.CurrentMigration);
        Assert.True(summary.DatabaseInit.WasExistingDatabaseMigrated);
        Assert.Equal("旧库门店", summary.StoreProfile.StoreName);
        Assert.Equal(123.45m, summary.StoreProfile.CashFloatAmount);
        Assert.Equal(4.321m, summary.StoreProfile.DefaultLowStockThreshold);
        Assert.True(summary.IdentityBootstrap.AdminUserCreated);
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
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // best effort
            }
        }
    }
}
