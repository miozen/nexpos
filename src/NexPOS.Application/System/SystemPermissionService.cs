using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

public sealed record SysPermissionView(
    long Id,
    string PermissionName,
    string PermissionType,
    long ParentId,
    string? Icon,
    string? Permission,
    string? RouterPath,
    string? ComponentName,
    string? ComponentPath,
    int Sort,
    bool Hidden,
    int Depth = 0);

public sealed record UpsertSysPermissionRequest(
    long? Id,
    string PermissionName,
    string PermissionType,
    long ParentId,
    string? Icon,
    string? Permission,
    string? RouterPath,
    string? ComponentName,
    string? ComponentPath,
    int Sort,
    bool Hidden);

/// <summary>
/// 1:1 复刻旧版系统资源权限管理（sys_permission）：
/// 支持目录（DIR）/ 菜单（MENU）/ 按钮（BUTTON）全量树形增删改查及级联删除子节点。
/// </summary>
public sealed class SystemPermissionService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<SystemPermissionService> _logger;

    public SystemPermissionService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<SystemPermissionService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public async Task<List<SysPermissionView>> ListTreeFlatAsync(string? keyword = null, string? permissionType = null, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleView);
        await EnsureSeededAsync(ct);

        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var all = await session.ListSysPermissionsAsync(ct);
        var byParent = all.GroupBy(x => x.ParentId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Sort).ThenBy(x => x.Id).ToList());

        var ordered = new List<SysPermissionView>();
        void Visit(long parentId, int depth)
        {
            if (!byParent.TryGetValue(parentId, out var children)) return;
            foreach (var c in children)
            {
                ordered.Add(new SysPermissionView(
                    c.Id, c.PermissionName, c.PermissionType, c.ParentId,
                    c.Icon, c.Permission, c.RouterPath, c.ComponentName, c.ComponentPath,
                    c.Sort, c.Hidden, depth));
                Visit(c.Id, depth + 1);
            }
        }
        Visit(0, 0);

        // 兜底孤儿节点
        var visitedIds = ordered.Select(x => x.Id).ToHashSet();
        foreach (var orphan in all.Where(x => !visitedIds.Contains(x.Id)))
        {
            ordered.Add(new SysPermissionView(
                orphan.Id, orphan.PermissionName, orphan.PermissionType, orphan.ParentId,
                orphan.Icon, orphan.Permission, orphan.RouterPath, orphan.ComponentName, orphan.ComponentPath,
                orphan.Sort, orphan.Hidden, 0));
        }

        var kw = (keyword ?? string.Empty).Trim();
        var type = (permissionType ?? string.Empty).Trim().ToUpperInvariant();
        return ordered
            .Where(x => string.IsNullOrEmpty(kw) ||
                        x.PermissionName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                        (x.Permission ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                        (x.RouterPath ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Where(x => string.IsNullOrEmpty(type) || string.Equals(x.PermissionType, type, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public Task<long> UpsertAsync(UpsertSysPermissionRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                if (request.Id is > 0)
                {
                    if (request.ParentId == request.Id.Value)
                        throw new BusinessException(BizErrorCode.ValidationFailed, "上级类目不能选择自身。");

                    var entity = await session.FindSysPermissionByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "权限节点不存在。");
                    entity.Update(
                        request.PermissionName, request.PermissionType, request.ParentId,
                        request.Icon, request.Permission, request.RouterPath,
                        request.ComponentName, request.ComponentPath, request.Sort, request.Hidden, now);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entity.Id;
                }

                var created = SysPermission.Create(
                    request.PermissionName, request.PermissionType, request.ParentId,
                    request.Icon, request.Permission, request.RouterPath,
                    request.ComponentName, request.ComponentPath, request.Sort, request.Hidden, now);
                await session.AddSysPermissionAsync(created, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增资源权限节点：{Name} ({Type})", created.PermissionName, created.PermissionType);
                return created.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    /// <summary>级联删除节点及其全部子节点（1:1 复刻旧版“确定删除该节点及其子节点?”逻辑）。</summary>
    public Task<int> DeleteCascadeAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var all = await session.ListSysPermissionsAsync(token);
                var toDeleteIds = new HashSet<long>();
                var queue = new Queue<long>();
                queue.Enqueue(id);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    if (!toDeleteIds.Add(cur)) continue;
                    foreach (var child in all.Where(x => x.ParentId == cur))
                    {
                        queue.Enqueue(child.Id);
                    }
                }

                var tracked = new List<SysPermission>();
                foreach (var delId in toDeleteIds)
                {
                    var item = await session.FindSysPermissionByIdAsync(delId, token);
                    if (item is not null) tracked.Add(item);
                }

                if (tracked.Count == 0)
                    throw new BusinessException(BizErrorCode.ValidationFailed, "权限节点不存在。");

                await session.RemoveSysPermissionsAsync(tracked, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                return tracked.Count;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private async Task EnsureSeededAsync(CancellationToken ct)
    {
        await using (var check = await _sessionFactory.CreateSessionAsync(ct))
        {
            if ((await check.ListSysPermissionsAsync(ct)).Count > 0) return;
        }

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            if ((await session.ListSysPermissionsAsync(token)).Count > 0) return;

            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;

                async Task<long> AddAsync(string name, string type, long parentId, string? icon, string? perm, string? route, string? compName, string? compPath, int sort)
                {
                    var p = SysPermission.Create(name, type, parentId, icon, perm, route, compName, compPath, sort, false, now);
                    await session.AddSysPermissionAsync(p, token);
                    await session.SaveChangesAsync(token);
                    return p.Id;
                }

                // 会员管理
                var dMember = await AddAsync("会员管理", SysPermission.TypeDir, 0, "user", null, "ums", null, null, 10);
                var mProfile = await AddAsync("会员档案", SysPermission.TypeMenu, dMember, "dot", PermissionCatalog.MemberView, "member", "MemberProfile", "ums/member/index", 11);
                await AddAsync("新增会员", SysPermission.TypeButton, mProfile, null, PermissionCatalog.MemberAdd, null, null, null, 1);
                await AddAsync("编辑会员", SysPermission.TypeButton, mProfile, null, PermissionCatalog.MemberEdit, null, null, null, 2);
                await AddAsync("删除会员", SysPermission.TypeButton, mProfile, null, PermissionCatalog.MemberDelete, null, null, null, 3);
                await AddAsync("会员排行", SysPermission.TypeMenu, dMember, "dot", PermissionCatalog.MemberView, "rank", "MemberRank", "ums/rank/index", 12);
                await AddAsync("资金流水", SysPermission.TypeMenu, dMember, "dot", PermissionCatalog.MemberView, "log", "MemberLog", "ums/log/index", 13);
                await AddAsync("会员权益", SysPermission.TypeMenu, dMember, "dot", PermissionCatalog.MemberView, "benefits", "MemberBenefit", "ums/benefit/index", 14);

                // 商品管理
                var dGoods = await AddAsync("商品管理", SysPermission.TypeDir, 0, "box", null, "gms", null, null, 20);
                var mGoods = await AddAsync("商品资料", SysPermission.TypeMenu, dGoods, "dot", PermissionCatalog.GoodsView, "goods", "Goods", "gms/goods/index", 21);
                await AddAsync("维护商品资料", SysPermission.TypeButton, mGoods, null, PermissionCatalog.GoodsEdit, null, null, null, 1);
                await AddAsync("品牌管理", SysPermission.TypeMenu, dGoods, "dot", PermissionCatalog.GoodsView, "brand", "Brand", "gms/brand/index", 22);
                await AddAsync("套餐管理", SysPermission.TypeMenu, dGoods, "dot", PermissionCatalog.GoodsView, "combo", "Combo", "gms/combo/index", 23);

                // 营销与订单
                var dOms = await AddAsync("营销管理", SysPermission.TypeDir, 0, "cart", null, "oms", null, null, 30);
                var mOrders = await AddAsync("销售单据", SysPermission.TypeMenu, dOms, "dot", PermissionCatalog.OrderList, "order", "Order", "oms/order/index", 31);
                await AddAsync("订单退款", SysPermission.TypeButton, mOrders, null, PermissionCatalog.OrderReturn, null, null, null, 1);
                await AddAsync("收银台结算", SysPermission.TypeButton, mOrders, null, PermissionCatalog.PosCashier, null, null, null, 2);

                // 财务与决策
                var dFin = await AddAsync("财务管理", SysPermission.TypeDir, 0, "money", null, "finance", null, null, 40);
                await AddAsync("今日财务大屏", SysPermission.TypeMenu, dFin, "dot", PermissionCatalog.OrderList, "today", "FinanceToday", "finance/today/index", 41);
                await AddAsync("交接班对账单", SysPermission.TypeMenu, dFin, "dot", PermissionCatalog.OrderList, "shift", "ShiftHandover", "finance/shift/index", 42);

                // 系统管理
                var dSys = await AddAsync("系统管理", SysPermission.TypeDir, 0, "setting", null, "system", null, null, 50);
                var mUser = await AddAsync("用户管理", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.UserView, "user", "User", "system/user/index", 51);
                await AddAsync("维护员工账号", SysPermission.TypeButton, mUser, null, PermissionCatalog.UserEdit, null, null, null, 1);
                await AddAsync("重置员工密码", SysPermission.TypeButton, mUser, null, PermissionCatalog.UserResetPassword, null, null, null, 2);
                var mRole = await AddAsync("角色管理", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.RoleView, "role", "Role", "system/role/index", 52);
                await AddAsync("维护角色权限", SysPermission.TypeButton, mRole, null, PermissionCatalog.RoleEdit, null, null, null, 1);
                await AddAsync("权限管理", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.RoleView, "permission", "Permission", "system/permission/index", 53);
                await AddAsync("字典管理", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.StoreView, "dict", "Dict", "system/dict/index", 54);
                await AddAsync("客显副屏配置", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.StoreView, "customerDisplay", "CustomerDisplay", "system/customerDisplay/index", 55);
                await AddAsync("小票打印配置", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.StoreView, "print", "PrintConfig", "system/print/index", 56);
                await AddAsync("经营策略与门店", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.StoreView, "strategy", "Strategy", "system/strategy/index", 57);
                var mBackup = await AddAsync("数据备份与恢复", SysPermission.TypeMenu, dSys, "dot", PermissionCatalog.BackupCreate, "backup", "Backup", "system/backup/index", 58);
                await AddAsync("创建热备与恢复", SysPermission.TypeButton, mBackup, null, PermissionCatalog.BackupCreate, null, null, null, 1);

                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }
}
