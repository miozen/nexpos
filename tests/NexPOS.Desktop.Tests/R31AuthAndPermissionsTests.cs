using NexPOS.Application.System;
using NexPOS.Desktop.Admin;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

/// <summary>
/// R3.1 登录认证与后台权限桌面端测试：用户/角色页面状态存储、菜单权限精准过滤。
/// </summary>
public sealed class R31AuthAndPermissionsTests
{
    [Fact]
    public void AdminWorkspaceStateStore_RetainsUserAndRolePageStates()
    {
        var store = new AdminWorkspaceStateStore();
        var userState = new UserManagementPageState("cashier", 1, 2, 50);
        var roleState = new RoleManagementPageState("CASHIER", "收银", 1, 1, 50);

        store.Set(AdminMenuTreeBuilder.KeySysUsers, userState);
        store.Set(AdminMenuTreeBuilder.KeySysRoles, roleState);

        Assert.Equal(userState, store.Get<UserManagementPageState>(AdminMenuTreeBuilder.KeySysUsers));
        Assert.Equal(roleState, store.Get<RoleManagementPageState>(AdminMenuTreeBuilder.KeySysRoles));

        store.Clear();
        Assert.Null(store.Get<UserManagementPageState>(AdminMenuTreeBuilder.KeySysUsers));
        Assert.Null(store.Get<RoleManagementPageState>(AdminMenuTreeBuilder.KeySysRoles));
    }

    [Fact]
    public void AdminMenuTree_SeparatesUserAndRoleVisibilityByAdminPermission()
    {
        var session = new CurrentUserSession();
        session.SignInAdmin(new AuthenticatedUser(
            2, "user_viewer", "人事专员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.UserView], StringComparer.Ordinal)));

        var tree = AdminMenuTreeBuilder.Build(session);
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeySysUsers));
        Assert.Null(AdminMenuTreeBuilder.FindByKey(tree, AdminMenuTreeBuilder.KeySysRoles));

        session.SignInAdmin(new AuthenticatedUser(
            3, "role_viewer", "权限专员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.RoleView], StringComparer.Ordinal)));

        var roleTree = AdminMenuTreeBuilder.Build(session);
        Assert.Null(AdminMenuTreeBuilder.FindByKey(roleTree, AdminMenuTreeBuilder.KeySysUsers));
        Assert.NotNull(AdminMenuTreeBuilder.FindByKey(roleTree, AdminMenuTreeBuilder.KeySysRoles));
    }
}
