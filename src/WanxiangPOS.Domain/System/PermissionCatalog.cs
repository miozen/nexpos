namespace WanxiangPOS.Domain.System;

/// <summary>
/// 单店权限码目录。权限码同时用于菜单可见性、按钮可用性与 Application 层业务校验。
/// 旧版 sys_permission.permission 码在 P6 导入时映射到本目录，目录外旧权限不继承。
/// </summary>
public static class PermissionCatalog
{
    public const string UserView = "system.user.view";
    public const string UserEdit = "system.user.edit";
    public const string UserResetPassword = "system.user.resetPassword";
    public const string RoleView = "system.role.view";
    public const string RoleEdit = "system.role.edit";
    public const string StoreView = "system.store.view";
    public const string StoreEdit = "system.store.edit";
    public const string BackupCreate = "system.backup.create";
    public const string GoodsView = "goods.view";
    public const string GoodsEdit = "goods.edit";
    public const string MemberView = "member.view";
    public const string MemberAdd = "member.add";
    public const string MemberEdit = "member.edit";
    public const string MemberDelete = "member.delete";

    /// <summary>P3 收银台与订单退款权限。</summary>
    public const string PosCashier = "pos.cashier";
    public const string OrderReturn = "oms.order.return";
    public const string OrderList = "oms.order.list";

    public static readonly IReadOnlyList<string> AllCodes =
    [
        UserView,
        UserEdit,
        UserResetPassword,
        RoleView,
        RoleEdit,
        StoreView,
        StoreEdit,
        BackupCreate,
        GoodsView,
        GoodsEdit,
        MemberView,
        MemberAdd,
        MemberEdit,
        MemberDelete,
        PosCashier,
        OrderReturn,
        OrderList
    ];

    public static bool IsKnown(string code) => !string.IsNullOrWhiteSpace(code) && AllCodes.Contains(code, StringComparer.Ordinal);

    public static string GetDisplayName(string code) => code switch
    {
        UserView => "查看员工账号",
        UserEdit => "新增和编辑员工账号",
        UserResetPassword => "重置员工密码",
        RoleView => "查看角色权限",
        RoleEdit => "维护角色权限",
        StoreView => "查看门店配置",
        StoreEdit => "维护门店配置",
        BackupCreate => "创建数据热备",
        GoodsView => "查看商品资料",
        GoodsEdit => "维护商品资料",
        MemberView => "查看会员档案",
        MemberAdd => "新增会员与导入老会员",
        MemberEdit => "编辑与合并会员",
        MemberDelete => "删除会员档案",
        PosCashier => "进入收银台",
        OrderReturn => "订单退款",
        OrderList => "查看销售订单",
        _ => code
    };
}
