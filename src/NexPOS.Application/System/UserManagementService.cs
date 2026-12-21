using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 员工账号管理。所有入口先做应用层权限校验，界面隐藏按钮不作为安全边界。
/// </summary>
public sealed class UserManagementService
{
    private static readonly Regex UsernamePattern = new("^[a-z0-9._-]{3,64}$", RegexOptions.Compiled);

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<UserManagementService> _logger;

    public UserManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<UserManagementService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<List<UserListItem>> ListUsersAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserView);
        return ReadAsync(async session =>
        {
            var users = await session.ListUsersAsync(ct);
            var roles = await session.ListRolesAsync(ct);
            var links = await session.ListUserRolesAsync(ct);
            return users.Select(user => new UserListItem(
                user.Id,
                user.Username,
                user.DisplayName,
                user.Enabled,
                user.IsBuiltin,
                user.MustChangePassword,
                user.LastLoginAtUtc,
                roles
                    .Where(role => links.Any(link => link.UserId == user.Id && link.RoleId == role.Id))
                    .Select(role => role.RoleCode)
                    .ToList())).ToList();
        }, ct);
    }

    public Task<List<RoleListItem>> ListAssignableRolesAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserEdit);
        return ReadAsync(async session =>
        {
            var roles = await session.ListRolesAsync(ct);
            var permissions = await session.ListRolePermissionsAsync(ct);
            return roles
                .Where(role => role.Enabled)
                .Select(role => new RoleListItem(
                    role.Id,
                    role.RoleCode,
                    role.RoleName,
                    role.Description,
                    role.IsBuiltin,
                    role.IsAdmin,
                    role.Enabled,
                    role.IsAdmin ? PermissionCatalog.AllCodes.Count : permissions.Count(x => x.RoleId == role.Id)))
                .ToList();
        }, ct);
    }

    public Task<UserDetail> GetUserAsync(long userId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserView);
        return ReadAsync(async session =>
        {
            var user = await session.FindUserByIdAsync(userId, ct);
            if (user is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "员工账号不存在。");
            }

            var roleIds = (await session.ListUserRolesByUserAsync(userId, ct))
                .Select(x => x.RoleId)
                .ToList();
            return new UserDetail(
                user.Id,
                user.Username,
                user.DisplayName,
                user.Enabled,
                user.IsBuiltin,
                user.MustChangePassword,
                user.LastLoginAtUtc,
                roleIds);
        }, ct);
    }

    public Task<long> CreateUserAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserEdit);
        ArgumentNullException.ThrowIfNull(request);
        var username = ValidateUsername(request.Username);
        ValidateDisplayName(request.DisplayName);
        PasswordHash.ValidatePasswordPolicy(request.Password);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                if (await session.FindUserByUsernameAsync(username, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.DuplicateUser, "登录账号已存在。");
                }

                var roleIds = await ValidateAssignableRoleIdsAsync(session, request.RoleIds, token);
                var user = AppUser.Create(
                    username,
                    request.DisplayName,
                    PasswordHash.Hash(request.Password),
                    DateTime.UtcNow,
                    mustChangePassword: true);
                await session.AddUserAsync(user, token);
                await session.SaveChangesAsync(token);

                foreach (var roleId in roleIds)
                {
                    await session.AddUserRoleAsync(new UserRole(user.Id, roleId), token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增员工账号成功。UserId={UserId}, Username={Username}", user.Id, user.Username);
                return user.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateUserAsync(UpdateUserRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserEdit);
        ArgumentNullException.ThrowIfNull(request);
        var username = ValidateUsername(request.Username);
        ValidateDisplayName(request.DisplayName);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var user = await session.FindUserByIdAsync(request.UserId, token);
                if (user is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "员工账号不存在。");
                }

                var duplicate = await session.FindUserByUsernameAsync(username, token);
                if (duplicate is not null && duplicate.Id != user.Id)
                {
                    throw new BusinessException(BizErrorCode.DuplicateUser, "登录账号已存在。");
                }

                user.SetUsername(username);
                user.SetDisplayName(request.DisplayName);

                if (user.IsBuiltin)
                {
                    var adminRole = await session.FindRoleByCodeAsync(RoleBuiltinCodes.Admin, token);
                    if (adminRole is null ||
                        request.RoleIds.Count != 1 ||
                        !request.RoleIds.Contains(adminRole.Id))
                    {
                        throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员账号的角色不可修改。");
                    }
                }
                else
                {
                    await ReplaceUserRolesAsync(session, user.Id, request.RoleIds, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("更新员工账号成功。UserId={UserId}", user.Id);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task SetUserEnabledAsync(long userId, bool enabled, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserEdit);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var user = await session.FindUserByIdAsync(userId, token);
                if (user is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "员工账号不存在。");
                }

                if (!enabled)
                {
                    var roles = await session.ListRolesAsync(token);
                    var links = await session.ListUserRolesAsync(token);
                    var adminRoleIds = roles.Where(x => x.IsAdmin).Select(x => x.Id).ToHashSet();
                    var hasAdminRole = links.Any(x => x.UserId == userId && adminRoleIds.Contains(x.RoleId));
                    if (hasAdminRole)
                    {
                        var users = await session.ListUsersAsync(token);
                        var enabledAdminCount = users.Count(item =>
                            item.Enabled &&
                            links.Any(link => link.UserId == item.Id && adminRoleIds.Contains(link.RoleId)));
                        if (enabledAdminCount <= 1)
                        {
                            throw new BusinessException(BizErrorCode.AdminProtected, "不能停用最后一个启用状态的管理员账号。");
                        }
                    }
                }

                user.SetEnabled(enabled, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("员工账号启用状态已更新。UserId={UserId}, Enabled={Enabled}", userId, enabled);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task ResetPasswordAsync(long userId, string newPassword, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.UserResetPassword);
        PasswordHash.ValidatePasswordPolicy(newPassword);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var user = await session.FindUserByIdAsync(userId, token);
                if (user is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "员工账号不存在。");
                }

                user.ReplacePasswordHash(PasswordHash.Hash(newPassword), mustChangePassword: true, DateTime.UtcNow);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);

                if (_currentUser.Current?.Id == userId)
                {
                    _currentUser.UpdateMustChangePassword(true);
                }

                _logger.LogInformation("管理员重置员工密码成功。UserId={UserId}", userId);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }

    private static string ValidateUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "登录账号不能为空。");
        }

        var normalized = username.Trim().ToLowerInvariant();
        if (!UsernamePattern.IsMatch(normalized))
        {
            throw new BusinessException(
                BizErrorCode.ValidationFailed,
                "登录账号只能包含小写字母、数字、点、下划线和短横线，长度 3 到 64 个字符。");
        }

        return normalized;
    }

    private static void ValidateDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "员工姓名不能为空且不得超过 64 个字符。");
        }
    }

    private static async Task<List<long>> ValidateAssignableRoleIdsAsync(
        IPersistenceSession session,
        IReadOnlyList<long> roleIds,
        CancellationToken ct)
    {
        var normalized = roleIds.Distinct().ToList();
        foreach (var roleId in normalized)
        {
            var role = await session.FindRoleByIdAsync(roleId, ct);
            if (role is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "所选角色不存在。");
            }

            if (role.IsAdmin)
            {
                throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员角色不能在员工管理中分配。");
            }
        }

        return normalized;
    }

    private static async Task ReplaceUserRolesAsync(
        IPersistenceSession session,
        long userId,
        IReadOnlyList<long> desiredRoleIds,
        CancellationToken ct)
    {
        var desired = desiredRoleIds.Distinct().ToHashSet();
        var existing = await session.ListUserRolesByUserAsync(userId, ct);
        foreach (var link in existing.Where(link => !desired.Contains(link.RoleId)))
        {
            await session.RemoveUserRoleAsync(link, ct);
        }

        var existingRoleIds = existing.Select(x => x.RoleId).ToHashSet();
        foreach (var roleId in desired.Where(roleId => !existingRoleIds.Contains(roleId)))
        {
            await session.AddUserRoleAsync(new UserRole(userId, roleId), ct);
        }
    }
}
