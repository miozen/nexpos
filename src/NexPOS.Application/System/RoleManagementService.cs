using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 角色与权限分配。内置 ADMIN 角色拥有全部权限且不可编辑。
/// </summary>
public sealed class RoleManagementService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<RoleManagementService> _logger;

    public RoleManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<RoleManagementService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<List<RoleListItem>> ListRolesAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleView);
        return ReadAsync(async session =>
        {
            var roles = await session.ListRolesAsync(ct);
            var permissions = await session.ListRolePermissionsAsync(ct);
            return roles.Select(role => new RoleListItem(
                role.Id,
                role.RoleCode,
                role.RoleName,
                role.Description,
                role.IsBuiltin,
                role.IsAdmin,
                role.Enabled,
                role.IsAdmin ? PermissionCatalog.AllCodes.Count : permissions.Count(x => x.RoleId == role.Id))).ToList();
        }, ct);
    }

    public Task<long> CreateRoleAsync(string roleCode, string roleName, string? description, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);
        var role = Role.Create(roleCode, roleName, description);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                if (await session.FindRoleByCodeAsync(role.RoleCode, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色编码已存在。");
                }

                await session.AddRoleAsync(role, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增角色成功。RoleId={RoleId}, RoleCode={RoleCode}", role.Id, role.RoleCode);
                return role.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateRoleAsync(long roleId, string roleName, string? description, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var role = await session.FindRoleByIdAsync(roleId, token);
                if (role is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色不存在。");
                }

                role.Update(roleName, description);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task SetRoleEnabledAsync(long roleId, bool enabled, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var role = await session.FindRoleByIdAsync(roleId, token);
                if (role is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色不存在。");
                }

                role.SetEnabled(enabled);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task DeleteRoleAsync(long roleId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var role = await session.FindRoleByIdAsync(roleId, token);
                if (role is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色不存在。");
                }

                if (role.IsBuiltin)
                {
                    throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员角色不可删除。");
                }

                if ((await session.ListUserRolesByRoleAsync(roleId, token)).Count > 0)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色已分配给员工，不能删除。");
                }

                await session.RemoveRoleAsync(role, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("删除角色成功。RoleId={RoleId}", roleId);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task<List<RolePermissionView>> GetRolePermissionsAsync(long roleId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleView);
        return ReadAsync(async session =>
        {
            var role = await session.FindRoleByIdAsync(roleId, ct);
            if (role is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "角色不存在。");
            }

            if (role.IsAdmin)
            {
                return PermissionCatalog.AllCodes
                    .Select(code => new RolePermissionView(code, PermissionCatalog.GetDisplayName(code), true))
                    .ToList();
            }

            var granted = (await session.ListRolePermissionsByRoleAsync(roleId, ct))
                .Select(x => x.PermissionCode)
                .ToHashSet(StringComparer.Ordinal);
            return PermissionCatalog.AllCodes
                .Select(code => new RolePermissionView(code, PermissionCatalog.GetDisplayName(code), granted.Contains(code)))
                .ToList();
        }, ct);
    }

    public Task SetRolePermissionsAsync(long roleId, IReadOnlyList<string> permissionCodes, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);
        ArgumentNullException.ThrowIfNull(permissionCodes);

        var desired = permissionCodes.Distinct(StringComparer.Ordinal).ToList();
        foreach (var code in desired.Where(code => !PermissionCatalog.IsKnown(code)))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"未知权限码：{code}");
        }

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var role = await session.FindRoleByIdAsync(roleId, token);
                if (role is null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "角色不存在。");
                }

                if (role.IsBuiltin)
                {
                    throw new BusinessException(BizErrorCode.AdminProtected, "内置管理员角色始终拥有全部权限，不可修改。");
                }

                var existing = await session.ListRolePermissionsByRoleAsync(roleId, token);
                var desiredSet = desired.ToHashSet(StringComparer.Ordinal);
                foreach (var item in existing.Where(item => !desiredSet.Contains(item.PermissionCode)))
                {
                    await session.RemoveRolePermissionAsync(item, token);
                }

                var existingCodes = existing.Select(x => x.PermissionCode).ToHashSet(StringComparer.Ordinal);
                foreach (var code in desired.Where(code => !existingCodes.Contains(code)))
                {
                    await session.AddRolePermissionAsync(new RolePermission(roleId, code), token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("角色权限已更新。RoleId={RoleId}, PermissionCount={Count}", roleId, desired.Count);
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
}
