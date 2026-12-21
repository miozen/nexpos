using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 员工账号。密码仅以哈希形式保存；旧版 BCrypt 哈希可原样迁移但必须首登重置。
/// </summary>
public sealed class AppUser
{
    public long Id { get; private set; }
    public string Username { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public bool Enabled { get; private set; }
    public bool IsBuiltin { get; private set; }
    public bool MustChangePassword { get; private set; }
    public DateTime? LastLoginAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private AppUser()
    {
    }

    public static AppUser Create(string username, string displayName, string passwordHash, DateTime utcNow, bool mustChangePassword)
    {
        var user = new AppUser();
        user.SetUsername(username);
        user.SetDisplayName(displayName);
        user.PasswordHash = !string.IsNullOrWhiteSpace(passwordHash)
            ? passwordHash
            : throw new BusinessException(BizErrorCode.ValidationFailed, "密码哈希不能为空。");
        user.Enabled = true;
        user.MustChangePassword = mustChangePassword;
        user.CreatedAtUtc = utcNow;
        user.UpdatedAtUtc = utcNow;
        return user;
    }

    public static AppUser CreateBuiltinAdmin(string passwordHash, DateTime utcNow)
    {
        var user = Create("admin", "系统管理员", passwordHash, utcNow, mustChangePassword: true);
        user.IsBuiltin = true;
        return user;
    }

    public void SetUsername(string username)
    {
        if (IsBuiltin && !string.Equals(username?.Trim(), "admin", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员账号不能改名。");
        }

        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "登录账号不能为空且不得超过 64 个字符。");
        }

        Username = username.Trim().ToLowerInvariant();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void SetDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "员工姓名不能为空且不得超过 64 个字符。");
        }

        DisplayName = displayName.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void ReplacePasswordHash(string passwordHash, bool mustChangePassword, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "密码哈希不能为空。");
        }

        PasswordHash = passwordHash;
        MustChangePassword = mustChangePassword;
        UpdatedAtUtc = utcNow;
    }

    public void SetEnabled(bool enabled, DateTime utcNow)
    {
        if (IsBuiltin && !enabled)
        {
            throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员账号不能停用。");
        }

        Enabled = enabled;
        UpdatedAtUtc = utcNow;
    }

    public void MarkLoggedIn(DateTime utcNow)
    {
        LastLoginAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }
}
