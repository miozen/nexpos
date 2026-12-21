using WanxiangPOS.Application.System;
using WanxiangPOS.Domain.System;

namespace WanxiangPOS.Desktop.Shell;

/// <summary>
/// 菜单可见性规则。仅负责展示；实际业务入口仍由 Application 层逐次校验权限。
/// </summary>
public static class MenuPermissionPolicy
{
    public static bool CanManageUsers(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.UserView) ||
        session.HasPermission(PermissionCatalog.UserEdit) ||
        session.HasPermission(PermissionCatalog.UserResetPassword);

    public static bool CanManageRoles(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.RoleView) ||
        session.HasPermission(PermissionCatalog.RoleEdit);

    public static bool CanManageStore(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.StoreView) ||
        session.HasPermission(PermissionCatalog.StoreEdit);

    public static bool CanBackup(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.BackupCreate);

    public static bool CanManageGoods(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.GoodsView) ||
        session.HasPermission(PermissionCatalog.GoodsEdit);

    /// <summary>P2.3：库存独立菜单沿用进销存权限码，语义与旧版 gms 菜单一致。</summary>
    public static bool CanManageInventory(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.GoodsView) ||
        session.HasPermission(PermissionCatalog.GoodsEdit);

    /// <summary>P2.4：会员档案菜单按会员权限码联动。</summary>
    public static bool CanManageMembers(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.MemberView) ||
        session.HasPermission(PermissionCatalog.MemberAdd) ||
        session.HasPermission(PermissionCatalog.MemberEdit) ||
        session.HasPermission(PermissionCatalog.MemberDelete);

    /// <summary>P3：收银台按 pos.cashier 权限联动。</summary>
    public static bool CanCashier(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.PosCashier);

    /// <summary>P3：销售订单菜单按订单列表/退款权限联动。</summary>
    public static bool CanManageOrders(CurrentUserSession session) =>
        session.HasPermission(PermissionCatalog.OrderList) ||
        session.HasPermission(PermissionCatalog.OrderReturn);
}
