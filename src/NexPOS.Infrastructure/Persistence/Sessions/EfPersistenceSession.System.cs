using Microsoft.EntityFrameworkCore;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>EfPersistenceSession 分部实现：门店配置、身份角色权限、打印/客显/品牌策略与系统字典表。</summary>
internal sealed partial class EfPersistenceSession
{

    public Task<StoreProfile?> GetPrimaryStoreProfileAsync(CancellationToken ct = default)
        => _dbContext.StoreProfiles.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    public async Task AddStoreProfileAsync(StoreProfile profile, CancellationToken ct = default)
        => await _dbContext.StoreProfiles.AddAsync(profile, ct);

    public Task<int> AdjustCashFloatAtomicallyAsync(long storeId, decimal delta, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        return _dbContext.StoreProfiles
            .Where(x => x.Id == storeId && x.CashFloatAmount + delta >= 0m)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.CashFloatAmount, x => x.CashFloatAmount + delta)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken ct = default)
        => _dbContext.AppUsers.FirstOrDefaultAsync(x => x.Username == username.ToLowerInvariant(), ct);

    public Task<AppUser?> FindUserByIdAsync(long userId, CancellationToken ct = default)
        => _dbContext.AppUsers.FirstOrDefaultAsync(x => x.Id == userId, ct);

    public Task<List<AppUser>> ListUsersAsync(CancellationToken ct = default)
        => _dbContext.AppUsers.AsNoTracking().OrderBy(x => x.Username).ToListAsync(ct);

    public async Task AddUserAsync(AppUser user, CancellationToken ct = default)
        => await _dbContext.AppUsers.AddAsync(user, ct);

    public Task RemoveUserAsync(AppUser user, CancellationToken ct = default)
    {
        _dbContext.AppUsers.Remove(user);
        return Task.CompletedTask;
    }

    public Task<Role?> FindRoleByIdAsync(long roleId, CancellationToken ct = default)
        => _dbContext.Roles.FirstOrDefaultAsync(x => x.Id == roleId, ct);

    public Task<Role?> FindRoleByCodeAsync(string roleCode, CancellationToken ct = default)
        => _dbContext.Roles.FirstOrDefaultAsync(x => x.RoleCode == roleCode.Trim().ToUpperInvariant(), ct);

    public Task<List<Role>> ListRolesAsync(CancellationToken ct = default)
        => _dbContext.Roles.AsNoTracking().OrderBy(x => x.RoleCode).ToListAsync(ct);

    public async Task AddRoleAsync(Role role, CancellationToken ct = default)
        => await _dbContext.Roles.AddAsync(role, ct);

    public Task RemoveRoleAsync(Role role, CancellationToken ct = default)
    {
        _dbContext.Roles.Remove(role);
        return Task.CompletedTask;
    }

    public Task<List<UserRole>> ListUserRolesAsync(CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().ToListAsync(ct);

    public Task<List<UserRole>> ListUserRolesByUserAsync(long userId, CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().Where(x => x.UserId == userId).ToListAsync(ct);

    public Task<List<UserRole>> ListUserRolesByRoleAsync(long roleId, CancellationToken ct = default)
        => _dbContext.UserRoles.AsNoTracking().Where(x => x.RoleId == roleId).ToListAsync(ct);

    public async Task AddUserRoleAsync(UserRole userRole, CancellationToken ct = default)
        => await _dbContext.UserRoles.AddAsync(userRole, ct);

    public Task RemoveUserRoleAsync(UserRole userRole, CancellationToken ct = default)
    {
        _dbContext.UserRoles.Remove(userRole);
        return Task.CompletedTask;
    }

    public Task<List<RolePermission>> ListRolePermissionsAsync(CancellationToken ct = default)
        => _dbContext.RolePermissions.AsNoTracking().ToListAsync(ct);

    public Task<List<RolePermission>> ListRolePermissionsByRoleAsync(long roleId, CancellationToken ct = default)
        => _dbContext.RolePermissions.AsNoTracking().Where(x => x.RoleId == roleId).ToListAsync(ct);

    public async Task AddRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default)
        => await _dbContext.RolePermissions.AddAsync(rolePermission, ct);

    public Task RemoveRolePermissionAsync(RolePermission rolePermission, CancellationToken ct = default)
    {
        _dbContext.RolePermissions.Remove(rolePermission);
        return Task.CompletedTask;
    }

    public Task<PrintConfig?> GetPrintConfigAsync(CancellationToken ct = default)
        => _dbContext.PrintConfigs.FirstOrDefaultAsync(x => x.Id == PrintConfig.SingletonId, ct);

    public async Task AddPrintConfigAsync(PrintConfig config, CancellationToken ct = default)
        => await _dbContext.PrintConfigs.AddAsync(config, ct);

    public Task<BusinessStrategy?> GetBusinessStrategyAsync(CancellationToken ct = default)
        => _dbContext.BusinessStrategies.FirstOrDefaultAsync(x => x.Id == BusinessStrategy.SingletonId, ct);

    public async Task AddBusinessStrategyAsync(BusinessStrategy strategy, CancellationToken ct = default)
        => await _dbContext.BusinessStrategies.AddAsync(strategy, ct);

    public Task<CustomerDisplayConfig?> GetCustomerDisplayConfigAsync(CancellationToken ct = default)
        => _dbContext.CustomerDisplayConfigs.FirstOrDefaultAsync(x => x.Id == CustomerDisplayConfig.SingletonId, ct);

    public async Task AddCustomerDisplayConfigAsync(CustomerDisplayConfig config, CancellationToken ct = default)
        => await _dbContext.CustomerDisplayConfigs.AddAsync(config, ct);

    public Task<List<BrandConfig>> ListBrandConfigsAsync(CancellationToken ct = default)
        => _dbContext.BrandConfigs.AsNoTracking().OrderBy(x => x.BrandCode).ToListAsync(ct);

    public Task<BrandConfig?> FindBrandConfigByCodeAsync(string brandCode, CancellationToken ct = default)
        => _dbContext.BrandConfigs.FirstOrDefaultAsync(x => x.BrandCode == brandCode.Trim().ToUpperInvariant(), ct);

    public async Task AddBrandConfigAsync(BrandConfig config, CancellationToken ct = default)
        => await _dbContext.BrandConfigs.AddAsync(config, ct);

    public Task RemoveBrandConfigAsync(BrandConfig config, CancellationToken ct = default)
    {
        _dbContext.BrandConfigs.Remove(config);
        return Task.CompletedTask;
    }


    // R3.9 真实字典表与树形资源权限表
    public Task<List<SysDict>> ListSysDictsAsync(CancellationToken ct = default)
        => _dbContext.SysDicts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public Task<SysDict?> FindSysDictByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysDicts.FirstOrDefaultAsync(x => x.Id == id, ct);

    public Task<SysDict?> FindSysDictByNameAsync(string dictName, CancellationToken ct = default)
        => _dbContext.SysDicts.FirstOrDefaultAsync(x => x.DictName == dictName, ct);

    public async Task AddSysDictAsync(SysDict dict, CancellationToken ct = default)
        => await _dbContext.SysDicts.AddAsync(dict, ct);

    public Task RemoveSysDictAsync(SysDict dict, CancellationToken ct = default)
    {
        _dbContext.SysDicts.Remove(dict);
        return Task.CompletedTask;
    }

    public Task<List<SysDictDetail>> ListSysDictDetailsAsync(string? dictName = null, CancellationToken ct = default)
    {
        var q = _dbContext.SysDictDetails.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(dictName))
        {
            q = q.Where(x => x.Dict == dictName);
        }
        return q.OrderBy(x => x.Sort).ThenBy(x => x.Id).ToListAsync(ct);
    }

    public Task<SysDictDetail?> FindSysDictDetailByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysDictDetails.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default)
        => await _dbContext.SysDictDetails.AddAsync(detail, ct);

    public Task RemoveSysDictDetailAsync(SysDictDetail detail, CancellationToken ct = default)
    {
        _dbContext.SysDictDetails.Remove(detail);
        return Task.CompletedTask;
    }

    public async Task RemoveSysDictDetailsByDictAsync(string dictName, CancellationToken ct = default)
    {
        var items = await _dbContext.SysDictDetails.Where(x => x.Dict == dictName).ToListAsync(ct);
        if (items.Count > 0)
        {
            _dbContext.SysDictDetails.RemoveRange(items);
        }
    }

    public Task<List<SysPermission>> ListSysPermissionsAsync(CancellationToken ct = default)
        => _dbContext.SysPermissions.AsNoTracking().OrderBy(x => x.Sort).ThenBy(x => x.Id).ToListAsync(ct);

    public Task<SysPermission?> FindSysPermissionByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.SysPermissions.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddSysPermissionAsync(SysPermission permission, CancellationToken ct = default)
        => await _dbContext.SysPermissions.AddAsync(permission, ct);

    public Task RemoveSysPermissionsAsync(IReadOnlyCollection<SysPermission> permissions, CancellationToken ct = default)
    {
        if (permissions.Count > 0)
        {
            _dbContext.SysPermissions.RemoveRange(permissions);
        }
        return Task.CompletedTask;
    }

}