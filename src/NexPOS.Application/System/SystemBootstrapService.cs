using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

public sealed record SystemBootstrapSummary(
    bool AdminRoleCreated,
    bool AdminUserCreated,
    bool AdminRoleAssignedToExistingUser,
    bool PrintConfigCreated,
    bool BusinessStrategyCreated);

/// <summary>
/// 幂等初始化内置 ADMIN 角色、初始管理员与默认配置。
/// 既有库升级时只补缺，不覆盖门店档案、账号资料或密码哈希。
/// </summary>
public sealed class SystemBootstrapService
{
    /// <summary>
    /// 新建库初始管理员密码。首次登录强制修改，密码哈希不明文落盘、不写日志。
    /// </summary>
    public const string InitialAdminPassword = "Admin@12345";

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly ILogger<SystemBootstrapService> _logger;

    public SystemBootstrapService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        ILogger<SystemBootstrapService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _logger = logger;
    }

    public Task<SystemBootstrapSummary> InitializeIdentityAsync(CancellationToken ct = default)
        => _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var result = new SystemBootstrapSummary(false, false, false, false, false);

                var adminRole = await session.FindRoleByCodeAsync(RoleBuiltinCodes.Admin, token);
                if (adminRole is null)
                {
                    adminRole = Role.CreateBuiltinAdmin();
                    await session.AddRoleAsync(adminRole, token);
                    await session.SaveChangesAsync(token);
                    result = result with { AdminRoleCreated = true };
                }

                var printConfig = await session.GetPrintConfigAsync(token);
                if (printConfig is null)
                {
                    await session.AddPrintConfigAsync(PrintConfig.CreateDefault(now), token);
                    await session.SaveChangesAsync(token);
                    result = result with { PrintConfigCreated = true };
                }

                var strategy = await session.GetBusinessStrategyAsync(token);
                if (strategy is null)
                {
                    await session.AddBusinessStrategyAsync(BusinessStrategy.CreateDefault(now), token);
                    await session.SaveChangesAsync(token);
                    result = result with { BusinessStrategyCreated = true };
                }

                var users = await session.ListUsersAsync(token);
                var userRoles = await session.ListUserRolesAsync(token);

                var builtinAdmin = users.FirstOrDefault(x => x.IsBuiltin && x.Enabled);
                if (builtinAdmin is null)
                {
                    var existingAdmin = await session.FindUserByUsernameAsync("admin", token);
                    if (existingAdmin is null)
                    {
                        var createdAdmin = AppUser.CreateBuiltinAdmin(PasswordHash.Hash(InitialAdminPassword), now);
                        await session.AddUserAsync(createdAdmin, token);
                        await session.SaveChangesAsync(token);
                        await session.AddUserRoleAsync(new UserRole(createdAdmin.Id, adminRole.Id), token);
                        await session.SaveChangesAsync(token);
                        result = result with { AdminUserCreated = true };
                    }
                    else if (!userRoles.Any(x => x.UserId == existingAdmin.Id && x.RoleId == adminRole.Id))
                    {
                        await session.AddUserRoleAsync(new UserRole(existingAdmin.Id, adminRole.Id), token);
                        await session.SaveChangesAsync(token);
                        result = result with { AdminRoleAssignedToExistingUser = true };
                    }
                }
                else if (!userRoles.Any(x => x.UserId == builtinAdmin.Id && x.RoleId == adminRole.Id))
                {
                    await session.AddUserRoleAsync(new UserRole(builtinAdmin.Id, adminRole.Id), token);
                    await session.SaveChangesAsync(token);
                    result = result with { AdminRoleAssignedToExistingUser = true };
                }

                users = await session.ListUsersAsync(token);
                userRoles = await session.ListUserRolesAsync(token);
                var hasEnabledAdmin = users.Any(user =>
                    user.Enabled && userRoles.Any(link => link.UserId == user.Id && link.RoleId == adminRole.Id));

                if (!hasEnabledAdmin)
                {
                    var candidate = users.FirstOrDefault(x => x.Enabled);
                    if (candidate is null)
                    {
                        var existingAdmin = await session.FindUserByUsernameAsync("admin", token);
                        if (existingAdmin is not null)
                        {
                            var tracked = await session.FindUserByIdAsync(existingAdmin.Id, token);
                            tracked?.SetEnabled(true, now);
                            candidate = tracked;
                            await session.SaveChangesAsync(token);
                            _logger.LogWarning("系统未发现可用管理员，已重新启用既有 admin 账号以恢复管理入口。");
                        }
                    }

                    if (candidate is not null &&
                        !userRoles.Any(link => link.UserId == candidate.Id && link.RoleId == adminRole.Id))
                    {
                        await session.AddUserRoleAsync(new UserRole(candidate.Id, adminRole.Id), token);
                        await session.SaveChangesAsync(token);
                        result = result with { AdminRoleAssignedToExistingUser = true };
                        _logger.LogWarning("系统未发现有效管理员，已将内置 ADMIN 角色补配给既有启用账号。");
                    }
                }

                await session.CommitAsync(token);
                return result;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
}

internal static class RoleBuiltinCodes
{
    public const string Admin = "ADMIN";
}
