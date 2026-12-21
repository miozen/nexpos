using NexPOS.Application.System;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

public sealed class P21PermissionUiTests
{
    [Fact]
    public void MenuPermissionPolicy_ShowsMenusByPermissionSnapshot()
    {
        var session = new CurrentUserSession();
        Assert.False(MenuPermissionPolicy.CanManageUsers(session));
        Assert.False(MenuPermissionPolicy.CanManageRoles(session));
        Assert.False(MenuPermissionPolicy.CanManageStore(session));
        Assert.False(MenuPermissionPolicy.CanBackup(session));

        session.SignIn(new AuthenticatedUser(
            1,
            "viewer01",
            "查看员",
            IsAdmin: false,
            MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.StoreView], StringComparer.Ordinal)));

        Assert.False(MenuPermissionPolicy.CanManageUsers(session));
        Assert.False(MenuPermissionPolicy.CanManageRoles(session));
        Assert.True(MenuPermissionPolicy.CanManageStore(session));
        Assert.False(MenuPermissionPolicy.CanBackup(session));

        session.SignOut();
        Assert.False(MenuPermissionPolicy.CanManageStore(session));
    }

    [Fact]
    public void CurrentUserSession_AdminBypassesKnownPermissions_ButLogoutClearsIdentity()
    {
        var session = new CurrentUserSession();
        session.SignIn(new AuthenticatedUser(
            2,
            "admin",
            "系统管理员",
            IsAdmin: true,
            MustChangePassword: false,
            Permissions: new HashSet<string>(StringComparer.Ordinal)));

        Assert.True(session.HasPermission(PermissionCatalog.BackupCreate));
        Assert.True(session.HasPermission(PermissionCatalog.PosCashier));
        session.EnsurePermission(PermissionCatalog.UserEdit);

        session.SignOut();
        var forbidden = Assert.Throws<BusinessException>(() => session.EnsurePermission(PermissionCatalog.UserEdit));
        Assert.Equal(BizErrorCode.Forbidden, forbidden.ErrorCode);
    }
}
