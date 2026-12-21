using NexPOS.Application.System;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Desktop.Tests;

public sealed class P22GoodsPermissionUiTests
{
    [Fact]
    public void MenuPermissionPolicy_ShowsGoodsMenu_ByGoodsPermissionSnapshot()
    {
        var session = new CurrentUserSession();
        Assert.False(MenuPermissionPolicy.CanManageGoods(session));

        session.SignIn(new AuthenticatedUser(
            1, "viewer", "查看员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.StoreView], StringComparer.Ordinal)));
        Assert.False(MenuPermissionPolicy.CanManageGoods(session));

        session.SignIn(new AuthenticatedUser(
            2, "goods", "商品员", IsAdmin: false, MustChangePassword: false,
            Permissions: new HashSet<string>([PermissionCatalog.GoodsView], StringComparer.Ordinal)));
        Assert.True(MenuPermissionPolicy.CanManageGoods(session));

        session.SignOut();
        Assert.False(MenuPermissionPolicy.CanManageGoods(session));
    }

    [Fact]
    public void MenuPermissionPolicy_AdminSeesGoodsMenu()
    {
        var session = new CurrentUserSession();
        session.SignIn(new AuthenticatedUser(
            3, "admin", "管理员", IsAdmin: true, MustChangePassword: false,
            Permissions: new HashSet<string>(StringComparer.Ordinal)));

        Assert.True(MenuPermissionPolicy.CanManageGoods(session));
        Assert.True(session.HasPermission(PermissionCatalog.GoodsEdit));
    }
}
