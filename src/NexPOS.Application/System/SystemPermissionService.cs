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
/// 完整纳管后台全部 7 个目录与所有菜单项，支持改名称、隐藏、调排序并实时驱动后台左侧导航树。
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

    /// <summary>供后台导航树加载实时目录/菜单配置（名称、隐藏、排序）。</summary>
    public async Task<List<SysPermissionView>> ListForNavigationAsync(CancellationToken ct = default)
    {
        await EnsureSeededAndReconciledAsync(ct);
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var all = await session.ListSysPermissionsAsync(ct);
        return all
            .Where(x => x.PermissionType is SysPermission.TypeDir or SysPermission.TypeMenu)
            .OrderBy(x => x.Sort).ThenBy(x => x.Id)
            .Select(c => new SysPermissionView(
                c.Id, c.PermissionName, c.PermissionType, c.ParentId,
                c.Icon, c.Permission, c.RouterPath, c.ComponentName, c.ComponentPath,
                c.Sort, c.Hidden, c.ParentId > 0 ? 1 : 0))
            .ToList();
    }

    public async Task<List<SysPermissionView>> ListTreeFlatAsync(string? keyword = null, string? permissionType = null, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.RoleView);
        await EnsureSeededAndReconciledAsync(ct);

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

    /// <summary>
    /// 幂等清理早期短路由脏数据，并补齐「仪表盘」「返回收银台」及全部 7 个目录与所有菜单项
    /// （以 RouterPath 唯一匹配，保留管理员已修改的名称/隐藏/排序）。
    /// </summary>
    private async Task EnsureSeededAndReconciledAsync(CancellationToken ct)
    {
        var obsoleteShortRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ums", "member", "rank", "log", "benefits",
            "gms", "goods", "brand", "combo",
            "oms", "order",
            "finance", "today", "shift",
            "system", "user", "role", "permission", "dict", "customerDisplay", "print", "strategy", "backup"
        };

        var topMenus = BuildTopLevelMenus();
        var blueprint = BuildFullMenuBlueprint();
        var requiredKeys = topMenus.Select(m => m.RouteKey)
            .Concat(blueprint.SelectMany(d => new[] { d.RouteKey }.Concat(d.Menus.Select(m => m.RouteKey))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using (var check = await _sessionFactory.CreateSessionAsync(ct))
        {
            var all = await check.ListSysPermissionsAsync(ct);
            var hasObsolete = all.Any(x => !string.IsNullOrWhiteSpace(x.RouterPath) && obsoleteShortRoutes.Contains(x.RouterPath!));
            var existingKeys = all
                .Where(x => !string.IsNullOrWhiteSpace(x.RouterPath))
                .Select(x => x.RouterPath!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!hasObsolete && requiredKeys.All(k => existingKeys.Contains(k))) return;
        }

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var existing = await session.ListSysPermissionsAsync(token);

            await session.BeginTransactionAsync(token);
            try
            {
                // 1. 清理旧短路由种子产生的重复目录/菜单及其子节点
                var obsoleteIds = existing
                    .Where(x => !string.IsNullOrWhiteSpace(x.RouterPath) && obsoleteShortRoutes.Contains(x.RouterPath!))
                    .Select(x => x.Id)
                    .ToHashSet();
                if (obsoleteIds.Count > 0)
                {
                    var expandedDelete = new HashSet<long>(obsoleteIds);
                    bool added;
                    do
                    {
                        added = false;
                        foreach (var item in existing)
                        {
                            if (expandedDelete.Contains(item.ParentId) && expandedDelete.Add(item.Id))
                                added = true;
                        }
                    } while (added);

                    var toRemove = new List<SysPermission>();
                    foreach (var delId in expandedDelete)
                    {
                        var tracked = await session.FindSysPermissionByIdAsync(delId, token);
                        if (tracked is not null) toRemove.Add(tracked);
                    }
                    if (toRemove.Count > 0)
                    {
                        await session.RemoveSysPermissionsAsync(toRemove, token);
                        await session.SaveChangesAsync(token);
                    }
                    existing = await session.ListSysPermissionsAsync(token);
                }

                var byRoute = existing
                    .Where(x => !string.IsNullOrWhiteSpace(x.RouterPath))
                    .GroupBy(x => x.RouterPath!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var now = DateTime.UtcNow;

                // 2. 补齐顶级独立菜单（仪表盘 / 返回收银台）
                foreach (var top in topMenus)
                {
                    if (byRoute.ContainsKey(top.RouteKey)) continue;
                    var createdTop = SysPermission.Create(
                        top.Title, SysPermission.TypeMenu, 0, "home", top.PermCode,
                        top.RouteKey, top.CompName, top.CompPath, top.Sort, false, now);
                    await session.AddSysPermissionAsync(createdTop, token);
                    await session.SaveChangesAsync(token);
                    byRoute[top.RouteKey] = createdTop;
                }

                // 3. 补齐全部 7 个目录及下属菜单
                foreach (var dir in blueprint)
                {
                    long dirId;
                    if (byRoute.TryGetValue(dir.RouteKey, out var existingDir))
                    {
                        dirId = existingDir.Id;
                    }
                    else
                    {
                        var createdDir = SysPermission.Create(dir.Title, SysPermission.TypeDir, 0, dir.Icon, null, dir.RouteKey, null, null, dir.Sort, false, now);
                        await session.AddSysPermissionAsync(createdDir, token);
                        await session.SaveChangesAsync(token);
                        dirId = createdDir.Id;
                        byRoute[dir.RouteKey] = createdDir;
                    }

                    foreach (var menu in dir.Menus)
                    {
                        if (byRoute.ContainsKey(menu.RouteKey)) continue;
                        var createdMenu = SysPermission.Create(
                            menu.Title, SysPermission.TypeMenu, dirId, "dot", menu.PermCode,
                            menu.RouteKey, menu.CompName, menu.CompPath, menu.Sort, false, now);
                        await session.AddSysPermissionAsync(createdMenu, token);
                        await session.SaveChangesAsync(token);
                        byRoute[menu.RouteKey] = createdMenu;
                    }
                }

                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private sealed record MenuSeed(string RouteKey, string Title, string? PermCode, string CompName, string CompPath, int Sort);
    private sealed record DirSeed(string RouteKey, string Title, string Icon, int Sort, MenuSeed[] Menus);

    private static MenuSeed[] BuildTopLevelMenus() =>
    [
        new("dashboard", "仪表盘", null, "Dashboard", "dashboard/index", 1),
        new("pos-return", "返回收银台", null, "PosCheckout", "pos/index", 2)
    ];

    private static DirSeed[] BuildFullMenuBlueprint() =>
    [
        new("grp-ums", "会员管理", "user", 10,
        [
            new("ums-member", "会员档案", PermissionCatalog.MemberView, "MemberProfile", "ums/member/index", 11),
            new("ums-rank", "会员排行", PermissionCatalog.MemberView, "MemberRank", "ums/rank/index", 12),
            new("ums-log", "资金流水", PermissionCatalog.MemberView, "MemberLog", "ums/log/index", 13),
            new("ums-status", "会员状态", PermissionCatalog.MemberView, "MemberStatus", "ums/status/index", 14),
            new("ums-benefits", "会员权益", PermissionCatalog.MemberView, "MemberBenefit", "ums/benefit/index", 15),
            new("ums-benefit-tiers", "权益档位管理", PermissionCatalog.MemberEdit, "BenefitTier", "ums/tier/index", 16),
            new("ums-amount-packages", "金额权益包管理", PermissionCatalog.MemberEdit, "AmountPackage", "ums/package/index", 17)
        ]),
        new("grp-gms", "商品管理", "box", 20,
        [
            new("gms-goods", "商品", PermissionCatalog.GoodsView, "Goods", "gms/goods/index", 21),
            new("gms-brand", "品牌", PermissionCatalog.GoodsView, "Brand", "gms/brand/index", 22),
            new("gms-combo", "套餐管理", PermissionCatalog.GoodsView, "Combo", "gms/combo/index", 23)
        ]),
        new("grp-oms", "营销管理", "cart", 30,
        [
            new("oms-order", "销售单据", PermissionCatalog.OrderList, "SalesOrder", "oms/order/index", 31),
            new("oms-analysis", "销售大盘", PermissionCatalog.OrderList, "SalesOverview", "oms/analysis/index", 32),
            new("oms-report", "经营业绩汇总报表", PermissionCatalog.OrderList, "PerformanceReport", "oms/report/index", 33),
            new("oms-marketing", "营销作战看板", PermissionCatalog.MemberView, "MarketingBoard", "oms/marketing/index", 34),
            new("pos-coupon-rule", "满减券规则", PermissionCatalog.MemberEdit, "CouponRule", "pos/coupon/index", 35)
        ]),
        new("grp-dec", "决策看板", "chart", 40,
        [
            new("dec-traffic", "客流时段分析", PermissionCatalog.OrderList, "TrafficAnalysis", "oms/analysis/traffic", 41),
            new("dec-tide", "潮汐趋势分析", PermissionCatalog.OrderList, "TideAnalysis", "oms/analysis/tide", 42),
            new("dec-turnover", "周转预警中心", PermissionCatalog.GoodsView, "TurnoverWarning", "gms/turnover/index", 43)
        ]),
        new("grp-fin", "财务管理", "money", 50,
        [
            new("fin-today", "今日财务大屏", PermissionCatalog.OrderList, "FinanceToday", "finance/today/index", 51),
            new("fin-shift", "交接班对账单", PermissionCatalog.OrderList, "ShiftHandover", "finance/shift/index", 52),
            new("fin-profit", "商品毛利排行", PermissionCatalog.OrderList, "ProfitBoard", "finance/profit/index", 53),
            new("fin-audit", "毛利快照审计", PermissionCatalog.OrderList, "GrossMarginAudit", "finance/audit/index", 54),
            new("fin-channel", "支付渠道占比分析", PermissionCatalog.OrderList, "PayChannelAnalysis", "finance/channel/index", 55),
            new("fin-risk", "收银风控雷达", PermissionCatalog.OrderList, "RiskRadar", "finance/risk/index", 56)
        ]),
        new("grp-inv", "库存管理", "store", 60,
        [
            new("inv-inbound", "采购入库", PermissionCatalog.GoodsView, "StockInbound", "inv/inbound/index", 61),
            new("inv-check", "库存盘点", PermissionCatalog.GoodsView, "StockCheck", "inv/check/index", 62),
            new("inv-outbound", "报损出库", PermissionCatalog.GoodsView, "StockOutbound", "inv/outbound/index", 63),
            new("inv-log", "库存流水", PermissionCatalog.GoodsView, "StockLog", "inv/log/index", 64),
            new("inv-analysis", "进销存分析报表", PermissionCatalog.GoodsView, "StockAnalysis", "inv/analysis/index", 65)
        ]),
        new("grp-sys", "系统管理", "setting", 70,
        [
            new("sys-user", "用户管理", PermissionCatalog.UserView, "User", "system/user/index", 71),
            new("sys-role", "角色管理", PermissionCatalog.RoleView, "Role", "system/role/index", 72),
            new("sys-permission", "权限管理", PermissionCatalog.RoleView, "Permission", "system/permission/index", 73),
            new("sys-dict", "字典管理", PermissionCatalog.StoreView, "Dict", "system/dict/index", 74),
            new("sys-customer-display", "客显副屏配置", PermissionCatalog.StoreView, "CustomerDisplay", "system/customerDisplay/index", 75),
            new("sys-print", "小票打印配置", PermissionCatalog.StoreView, "PrintConfig", "system/print/index", 76),
            new("sys-strategy", "经营策略与门店", PermissionCatalog.StoreView, "Strategy", "system/strategy/index", 77),
            new("sys-backup", "数据备份与恢复", PermissionCatalog.BackupCreate, "Backup", "system/backup/index", 78),
            new("sys-cloud", "NexPos云同步", PermissionCatalog.StoreView, "CloudSync", "system/cloud/index", 79)
        ])
    ];
}
