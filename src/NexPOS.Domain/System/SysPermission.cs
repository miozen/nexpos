using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>系统资源权限树（1:1 对齐旧版 sys_permission：DIR 目录 / MENU 菜单 / BUTTON 按钮）。</summary>
public sealed class SysPermission
{
    public const string TypeDir = "DIR";
    public const string TypeMenu = "MENU";
    public const string TypeButton = "BUTTON";

    public long Id { get; private set; }
    public string PermissionName { get; private set; } = string.Empty;
    public string PermissionType { get; private set; } = TypeDir;
    public long ParentId { get; private set; }
    public string? Icon { get; private set; }
    public string? Permission { get; private set; }
    public string? RouterPath { get; private set; }
    public string? ComponentName { get; private set; }
    public string? ComponentPath { get; private set; }
    public int Sort { get; private set; } = 999;
    public bool Hidden { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private SysPermission() { }

    public static SysPermission Create(
        string permissionName,
        string permissionType,
        long parentId,
        string? icon,
        string? permission,
        string? routerPath,
        string? componentName,
        string? componentPath,
        int sort,
        bool hidden,
        DateTime utcNow)
    {
        var entity = new SysPermission
        {
            CreatedAtUtc = utcNow
        };
        entity.Update(permissionName, permissionType, parentId, icon, permission, routerPath, componentName, componentPath, sort, hidden, utcNow);
        return entity;
    }

    public void Update(
        string permissionName,
        string permissionType,
        long parentId,
        string? icon,
        string? permission,
        string? routerPath,
        string? componentName,
        string? componentPath,
        int sort,
        bool hidden,
        DateTime utcNow)
    {
        var name = (permissionName ?? string.Empty).Trim();
        if (name.Length is < 2 or > 40)
            throw new BusinessException(BizErrorCode.ValidationFailed, "权限名称/标题长度必须在 2 到 40 个字符之间。");

        var type = (permissionType ?? string.Empty).Trim().ToUpperInvariant();
        if (type is not (TypeDir or TypeMenu or TypeButton))
            throw new BusinessException(BizErrorCode.ValidationFailed, "资源类型仅支持目录（DIR）、菜单（MENU）或按钮（BUTTON）。");

        var permCode = string.IsNullOrWhiteSpace(permission) ? null : permission.Trim();
        if (type == TypeButton && string.IsNullOrWhiteSpace(permCode))
            throw new BusinessException(BizErrorCode.ValidationFailed, "按钮类型必须填写权限标识。");

        PermissionName = name;
        PermissionType = type;
        ParentId = Math.Max(0, parentId);
        Icon = string.IsNullOrWhiteSpace(icon) ? null : icon.Trim();
        Permission = permCode;
        RouterPath = string.IsNullOrWhiteSpace(routerPath) ? null : routerPath.Trim();
        ComponentName = string.IsNullOrWhiteSpace(componentName) ? null : componentName.Trim();
        ComponentPath = string.IsNullOrWhiteSpace(componentPath) ? null : componentPath.Trim();
        Sort = Math.Clamp(sort, 0, 999);
        Hidden = hidden;
        UpdatedAtUtc = utcNow;
    }
}
