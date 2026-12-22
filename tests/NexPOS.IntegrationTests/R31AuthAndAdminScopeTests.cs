using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

/// <summary>
/// R3.1 端到端集成测试：独立后台管理员作用域下的用户管理、角色权限管理、
/// 内置 admin/ADMIN 保护、D-019 简密码策略与本人改密验证。
/// </summary>
public sealed class R31AuthAndAdminScopeTests : IDisposable
{
    private readonly string _tempRoot;

    public R31AuthAndAdminScopeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"nx_r31_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task AdminScopedUserRoleManagement_EnforcesPermissionsAndProtections()
    {
        var storage = WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, "data"),
            wanxiangDataRootEnv: null,
            environmentName: "Test");

        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        await using var sp = services.BuildServiceProvider();

        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var session = sp.GetRequiredService<CurrentUserSession>();
        var userService = sp.GetRequiredService<UserManagementService>();
        var roleService = sp.GetRequiredService<RoleManagementService>();

        // 1. 管理员独立登录并在后台作用域内创建“仅查用户”角色与员工
        var admin = await auth.AuthenticateAdminAsync("admin", SystemBootstrapService.InitialAdminPassword);
        long viewerRoleId;
        long viewerUserId;
        using (session.BeginAdminScope())
        {
            // D-019：允许 1 位任意非空白密码
            await auth.ChangeOwnPasswordAsync(admin.Id, SystemBootstrapService.InitialAdminPassword, "1");
            Assert.False(session.AdminUser!.MustChangePassword);

            viewerRoleId = await roleService.CreateRoleAsync("USER_VIEWER", "人事只读", "仅查看员工");
            await roleService.SetRolePermissionsAsync(viewerRoleId, [PermissionCatalog.UserView]);
            viewerUserId = await userService.CreateUserAsync(new CreateUserRequest("hr01", "人事专员", "a", [viewerRoleId]));

            // 内置 admin 不可停用
            var users = await userService.ListUsersAsync();
            var builtinAdmin = users.Single(x => x.IsBuiltin);
            await Assert.ThrowsAsync<BusinessException>(() => userService.SetUserEnabledAsync(builtinAdmin.Id, false));

            // 内置 ADMIN 角色不可删除
            var roles = await roleService.ListRolesAsync();
            var builtinRole = roles.Single(x => x.IsBuiltin);
            await Assert.ThrowsAsync<BusinessException>(() => roleService.DeleteRoleAsync(builtinRole.Id));
        }

        auth.LogoutAdmin();

        // 2. hr01 独立登录后台：可查用户，不可新增用户、不可重置密码、不可查角色
        await auth.AuthenticateAdminAsync("hr01", "a");
        using (session.BeginAdminScope())
        {
            var users = await userService.ListUsersAsync();
            Assert.Contains(users, x => x.Username == "hr01");

            await Assert.ThrowsAsync<BusinessException>(() =>
                userService.CreateUserAsync(new CreateUserRequest("illegal", "越权账号", "1", [viewerRoleId])));
            await Assert.ThrowsAsync<BusinessException>(() =>
                userService.ResetPasswordAsync(viewerUserId, "2"));
            await Assert.ThrowsAsync<BusinessException>(() =>
                roleService.ListRolesAsync());
        }

        auth.LogoutAdmin();
        Assert.False(session.IsAdminSessionActive);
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
            // ignore Windows file cleanup races
        }
    }
}
