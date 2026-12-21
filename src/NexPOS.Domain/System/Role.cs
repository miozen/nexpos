using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 单店角色。内置 ADMIN 角色拥有全部权限且不可删除、不可停用、不可取消管理员标识。
/// </summary>
public sealed class Role
{
    public long Id { get; private set; }
    public string RoleCode { get; private set; } = string.Empty;
    public string RoleName { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public bool IsBuiltin { get; private set; }
    public bool IsAdmin { get; private set; }
    public bool Enabled { get; private set; }

    private Role()
    {
    }

    public static Role CreateBuiltinAdmin()
    {
        return new Role
        {
            RoleCode = "ADMIN",
            RoleName = "系统管理员",
            Description = "内置管理员角色，拥有全部权限且不可删除。",
            IsBuiltin = true,
            IsAdmin = true,
            Enabled = true
        };
    }

    public static Role Create(string roleCode, string roleName, string? description)
    {
        if (string.IsNullOrWhiteSpace(roleCode) || roleCode.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "角色编码不能为空且不得超过 64 个字符。");
        }

        if (string.IsNullOrWhiteSpace(roleName) || roleName.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "角色名称不能为空且不得超过 64 个字符。");
        }

        var normalized = roleCode.Trim().ToUpperInvariant();
        if (normalized == "ADMIN")
        {
            throw new BusinessException(BizErrorCode.AdminProtected, "ADMIN 为内置管理员角色编码，不能重复创建。");
        }

        return new Role
        {
            RoleCode = normalized,
            RoleName = roleName.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            IsBuiltin = false,
            IsAdmin = false,
            Enabled = true
        };
    }

    public void Update(string roleName, string? description)
    {
        if (IsBuiltin)
        {
            throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员角色不可修改名称或说明。");
        }

        if (string.IsNullOrWhiteSpace(roleName) || roleName.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "角色名称不能为空且不得超过 64 个字符。");
        }

        RoleName = roleName.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public void SetEnabled(bool enabled)
    {
        if (IsBuiltin && !enabled)
        {
            throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员角色不可停用。");
        }

        Enabled = enabled;
    }
}
