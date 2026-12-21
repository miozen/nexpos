using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 认证与本人密码管理。权限快照在登录成功后写入 CurrentUserSession，业务用例独立校验。
/// </summary>
public sealed class AuthenticationService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<AuthenticationService> _logger;

    public AuthenticationService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<AuthenticationService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<AuthenticatedUser> LoginAsync(string username, string password, CancellationToken ct = default)
        => AuthenticateCoreAsync(username, password, isAdminSession: false, ct);

    /// <summary>
    /// 后台管理二次身份验证：建立独立管理员会话，不影响收银台原有收银员会话（UI-003 / UI-014）。
    /// </summary>
    public Task<AuthenticatedUser> AuthenticateAdminAsync(string username, string password, CancellationToken ct = default)
        => AuthenticateCoreAsync(username, password, isAdminSession: true, ct);

    /// <summary>查询可用于登录界面选择的启用账号列表（仅返回账号与展示名，不含密码哈希）。</summary>
    public async Task<IReadOnlyList<LoginAccountOption>> ListLoginAccountsAsync(CancellationToken ct = default)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var users = await session.ListUsersAsync(ct);
        return users
            .Where(x => x.Enabled)
            .OrderByDescending(x => string.Equals(x.Username, "admin", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Username, StringComparer.OrdinalIgnoreCase)
            .Select(x => new LoginAccountOption(x.Username, x.DisplayName))
            .ToList();
    }

    private Task<AuthenticatedUser> AuthenticateCoreAsync(
        string username,
        string password,
        bool isAdminSession,
        CancellationToken ct)
    {
        var normalizedUsername = ValidateUsername(username);
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "密码不能为空。");
        }

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var user = await session.FindUserByUsernameAsync(normalizedUsername, token);
                if (user is null)
                {
                    throw new BusinessException(BizErrorCode.AuthenticationFailed, "账号或密码不正确。");
                }

                if (!user.Enabled)
                {
                    throw new BusinessException(BizErrorCode.UserDisabled, "该账号已停用，请联系管理员。");
                }

                if (PasswordHash.IsLegacy(user.PasswordHash))
                {
                    throw new BusinessException(
                        BizErrorCode.LegacyPasswordResetRequired,
                        "该账号仍使用旧版密码哈希，请联系管理员重置密码后登录。");
                }

                if (!PasswordHash.Verify(user.PasswordHash, password))
                {
                    throw new BusinessException(BizErrorCode.AuthenticationFailed, "账号或密码不正确。");
                }

                var permissions = await LoadPermissionsAsync(session, user.Id, token);
                user.MarkLoggedIn(DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                var authenticated = new AuthenticatedUser(
                    user.Id,
                    user.Username,
                    user.DisplayName,
                    permissions.IsAdmin,
                    user.MustChangePassword,
                    permissions.Codes);
                if (isAdminSession)
                {
                    _currentUser.SignInAdmin(authenticated);
                    _logger.LogInformation("后台独立管理员登录成功。UserId={UserId}, Username={Username}", user.Id, user.Username);
                }
                else
                {
                    _currentUser.SignIn(authenticated);
                    _logger.LogInformation("用户登录成功。UserId={UserId}, Username={Username}", user.Id, user.Username);
                }

                return authenticated;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task ChangeOwnPasswordAsync(long userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        _currentUser.EnsureAuthenticated();
        var current = _currentUser.Current!;
        if (current.Id != userId)
        {
            throw new BusinessException(BizErrorCode.Forbidden, "只能修改当前登录账号的密码。");
        }

        PasswordHash.ValidatePasswordPolicy(newPassword);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var user = await session.FindUserByIdAsync(userId, token);
                if (user is null || !user.Enabled)
                {
                    throw new BusinessException(BizErrorCode.AuthenticationFailed, "请先登录。");
                }

                if (PasswordHash.IsLegacy(user.PasswordHash))
                {
                    throw new BusinessException(
                        BizErrorCode.LegacyPasswordResetRequired,
                        "旧版密码哈希不能直接修改，请联系管理员重置。");
                }

                if (!PasswordHash.Verify(user.PasswordHash, currentPassword))
                {
                    throw new BusinessException(BizErrorCode.AuthenticationFailed, "当前密码不正确。");
                }

                user.ReplacePasswordHash(PasswordHash.Hash(newPassword), mustChangePassword: false, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                _currentUser.UpdateMustChangePassword(false);
                _logger.LogInformation("用户修改密码成功。UserId={UserId}", userId);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public void Logout()
    {
        var user = _currentUser.CashierUser;
        _currentUser.SignOut();
        if (user is not null)
        {
            _logger.LogInformation("用户退出登录。UserId={UserId}, Username={Username}", user.Id, user.Username);
        }
    }

    public void LogoutAdmin()
    {
        var admin = _currentUser.AdminUser;
        _currentUser.SignOutAdmin();
        if (admin is not null)
        {
            _logger.LogInformation("后台管理员会话已释放。UserId={UserId}, Username={Username}", admin.Id, admin.Username);
        }
    }

    private static string ValidateUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "登录账号不能为空且不得超过 64 个字符。");
        }

        return username.Trim().ToLowerInvariant();
    }

    private static async Task<(bool IsAdmin, IReadOnlySet<string> Codes)> LoadPermissionsAsync(
        IPersistenceSession session,
        long userId,
        CancellationToken ct)
    {
        var userRoles = await session.ListUserRolesByUserAsync(userId, ct);
        if (userRoles.Count == 0)
        {
            return (false, new HashSet<string>(StringComparer.Ordinal));
        }

        var roleIds = userRoles.Select(x => x.RoleId).ToHashSet();
        var roles = await session.ListRolesAsync(ct);
        var activeRoles = roles.Where(x => roleIds.Contains(x.Id) && x.Enabled).ToList();
        if (activeRoles.Count == 0)
        {
            return (false, new HashSet<string>(StringComparer.Ordinal));
        }

        if (activeRoles.Any(x => x.IsAdmin))
        {
            return (true, new HashSet<string>(PermissionCatalog.AllCodes, StringComparer.Ordinal));
        }

        var rolePermissions = await session.ListRolePermissionsAsync(ct);
        var activeRoleIds = activeRoles.Select(x => x.Id).ToHashSet();
        var codes = rolePermissions
            .Where(x => activeRoleIds.Contains(x.RoleId))
            .Select(x => x.PermissionCode)
            .ToHashSet(StringComparer.Ordinal);
        return (false, codes);
    }
}

public sealed record LoginAccountOption(string Username, string DisplayName);
