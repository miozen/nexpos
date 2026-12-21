using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>角色与权限码的关联。权限码必须属于 PermissionCatalog。</summary>
public sealed class RolePermission
{
    public long RoleId { get; private set; }
    public string PermissionCode { get; private set; } = string.Empty;

    private RolePermission()
    {
    }

    public RolePermission(long roleId, string permissionCode)
    {
        if (!PermissionCatalog.IsKnown(permissionCode))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"未知权限码：{permissionCode}");
        }

        RoleId = roleId;
        PermissionCode = permissionCode;
    }
}
