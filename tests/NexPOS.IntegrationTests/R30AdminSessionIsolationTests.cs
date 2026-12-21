using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// R3.0 独立后台管理员会话与权限隔离端到端集成测试（UI-003 / UI-014）。
/// </summary>
public sealed class R30AdminSessionIsolationTests : IDisposable
{
    private readonly string _tempRoot;

    public R30AdminSessionIsolationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"nx_r30_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task IndependentAdminSession_IsolatesPermissionsAndReleasesOnExit()
    {
        var storage = WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, "data"),
            wanxiangDataRootEnv: null,
            environmentName: "Test");

        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        await using var sp = services.BuildServiceProvider();

        var startup = sp.GetRequiredService<StartupRuntimeService>();
        await startup.InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var session = sp.GetRequiredService<CurrentUserSession>();
        var roleService = sp.GetRequiredService<RoleManagementService>();
        var userService = sp.GetRequiredService<UserManagementService>();
        var memberService = sp.GetRequiredService<MemberManagementService>();

        // 1. 管理员创建仅含 pos.cashier 权限的收银员角色与账号
        await auth.LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);
        var cashierRoleId = await roleService.CreateRoleAsync("CASHIER_ONLY", "仅收银", "仅收银权限");
        await roleService.SetRolePermissionsAsync(cashierRoleId, [PermissionCatalog.PosCashier]);
        await userService.CreateUserAsync(new CreateUserRequest("cashier_r30", "收银员A", "123456", [cashierRoleId]));
        auth.Logout();

        // 2. 验证登录账号列表返回启用账号
        var accounts = await auth.ListLoginAccountsAsync();
        Assert.Contains(accounts, x => x.Username == "admin");
        Assert.Contains(accounts, x => x.Username == "cashier_r30");

        // 3. 收银员 A 登录收银台：无法调用后台会员服务
        var cashier = await auth.LoginAsync("cashier_r30", "123456");
        Assert.Equal("cashier_r30", cashier.Username);
        await Assert.ThrowsAsync<BusinessException>(() =>
            memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 50)));

        // 4. 管理员 B 通过后台二次认证登录：收银员 A 权限保持不变
        var admin = await auth.AuthenticateAdminAsync("admin", SystemBootstrapService.InitialAdminPassword);
        Assert.Equal("admin", admin.Username);
        Assert.Equal("cashier_r30", session.CashierUser?.Username);
        Assert.Equal("admin", session.AdminUser?.Username);

        // 后台作用域外依然是收银员 A，不可越权访问会员管理
        await Assert.ThrowsAsync<BusinessException>(() =>
            memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 50)));

        // 5. 后台作用域内使用管理员 B 权限执行真实分页与新增
        using (session.BeginAdminScope())
        {
            await memberService.UpsertAsync(new MemberUpsertRequest(
                null, "测试会员01", "MEMBER", "13800138011", "", "", "", "", 0m, "后台管理员新增", new Dictionary<string, string>()));
            var page = await memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 50));
            Assert.Equal(1, page.Total);
            Assert.Equal(50, page.Size);
            Assert.Single(page.Items);
        }

        // 6. 退出后台后立即释放管理员 B 会话，收银员 A 保持在线；再次进入后台作用域被拒
        auth.LogoutAdmin();
        Assert.False(session.IsAdminSessionActive);
        Assert.Null(session.AdminUser);
        Assert.Equal("cashier_r30", session.CashierUser?.Username);

        using (session.BeginAdminScope())
        {
            await Assert.ThrowsAsync<BusinessException>(() =>
                memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 50)));
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignore temp cleanup races on Windows
        }
    }
}
