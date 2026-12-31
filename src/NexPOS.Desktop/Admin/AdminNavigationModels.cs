using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using NexPOS.Application.System;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin;

/// <summary>
/// 后台管理工作台页面契约：支持按需加载、会话状态分离与未保存修改离开确认（UI-015 / UI-021）。
/// </summary>
public interface IAdminPage
{
    string PageKey { get; }
    bool HasUnsavedChanges { get; }
    string UnsavedChangesMessage { get; }
    void SaveState(AdminWorkspaceStateStore store);
    void DisposePage();
}

/// <summary>
/// 后台会话级页面状态存储：与页面实例分离，退出后台时随管理员会话一并清空（UI-015）。
/// </summary>
public sealed class AdminWorkspaceStateStore
{
    private readonly Dictionary<string, object> _states = new(StringComparer.Ordinal);

    public T? Get<T>(string key) where T : class =>
        _states.TryGetValue(key, out var value) ? value as T : null;

    public void Set<T>(string key, T state) where T : class
    {
        ArgumentNullException.ThrowIfNull(state);
        _states[key] = state;
    }

    public void Clear() => _states.Clear();
}

public sealed record MemberProfilePageState(
    string Keyword,
    int Page,
    int PageSize,
    string OrderBy,
    string OrderDirection);

public sealed record MemberRankPageState(
    string Keyword,
    int RankKindIndex,
    int Page,
    int PageSize);

public sealed record MemberLogPageState(
    string Keyword,
    int TypeIndex,
    int OperateIndex,
    int Page,
    int PageSize);

public sealed record MemberStatusPageState(
    string Keyword,
    int DaysIndex,
    int Page,
    int PageSize);

public sealed record StockLogPageState(
    string Keyword,
    int TypeIndex,
    int Page,
    int PageSize);

public sealed record StockAnalysisPageState(
    string Keyword,
    DateTime? StartDate,
    DateTime? EndDate,
    int Page,
    int PageSize);

public sealed record TurnoverWarningPageState(string Keyword);

public sealed record SalesOrderPageState(
    string Keyword,
    int StatusIndex,
    DateTime? StartDate,
    DateTime? EndDate,
    int Page,
    int PageSize);

public sealed record UserManagementPageState(
    string Keyword,
    int StatusFilterIndex,
    int Page,
    int PageSize);

public sealed record RoleManagementPageState(
    string Keyword,
    int StatusFilterIndex,
    int Page,
    int PageSize);

public sealed record GoodsManagementPageState(
    string Keyword,
    long? BrandId,
    long? CategoryId,
    int StatusFilterIndex,
    int Page,
    int PageSize);

public sealed record BrandManagementPageState(
    string Keyword,
    int Page,
    int PageSize);

public sealed record ComboManagementPageState(
    string Keyword,
    int StatusFilterIndex,
    int Page,
    int PageSize);

/// <summary>
/// 后台左侧多级树形导航节点（支持一级 / 二级 / 三级菜单及同时展开，UI-008 / R2-001）。
/// </summary>
public sealed class AdminMenuNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isActiveInRail;

    public required string Key { get; init; }
    public required string Title { get; init; }
    public string IconGlyph { get; init; } = "•";
    public string BreadcrumbPath { get; init; } = string.Empty;
    public string PlannedStage { get; init; } = string.Empty;
    public bool IsImplemented { get; init; }
    public IReadOnlyList<string> RequiredPermissions { get; init; } = Array.Empty<string>();
    public ObservableCollection<AdminMenuNode> Children { get; } = [];

    public bool IsGroup => Children.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>折叠态纯图标导航栏中，当前节点或其子节点处于激活页时高亮。</summary>
    public bool IsActiveInRail
    {
        get => _isActiveInRail;
        set
        {
            if (_isActiveInRail != value)
            {
                _isActiveInRail = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 以原 Money-POS `sys_permission` 实际菜单为基线构建后台导航树（R2-001），
/// 移除单店已确认不做的“租户管理”，并严格按独立管理员会话权限过滤（UI-014）。
/// </summary>
public static class AdminMenuTreeBuilder
{
    public const string KeyDashboard = "dashboard";
    public const string KeyPosReturn = "pos-return";
    public const string KeyMemberProfile = "ums-member";
    public const string KeyMemberRank = "ums-rank";
    public const string KeyMemberLog = "ums-log";
    public const string KeyMemberStatus = "ums-status";
    public const string KeyMemberBenefits = "ums-benefits";
    public const string KeyBenefitTiers = "ums-benefit-tiers";
    public const string KeyAmountPackages = "ums-amount-packages";
    public const string KeyGoodsList = "gms-goods";
    public const string KeyGoodsBrand = "gms-brand";
    public const string KeyGoodsCombo = "gms-combo";
    public const string KeySalesOrders = "oms-order";
    public const string KeySalesOverview = "oms-analysis";
    public const string KeyPerformanceReport = "oms-report";
    public const string KeyMarketingBoard = "oms-marketing";
    public const string KeyCouponRules = "pos-coupon-rule";
    public const string KeyTrafficAnalysis = "dec-traffic";
    public const string KeyTideAnalysis = "dec-tide";
    public const string KeyTurnoverWarning = "dec-turnover";
    public const string KeyFinanceToday = "fin-today";
    public const string KeyShiftHandover = "fin-shift";
    public const string KeyProfitBoard = "fin-profit";
    public const string KeyGrossMarginAudit = "fin-audit";
    public const string KeyPayChannelAnalysis = "fin-channel";
    public const string KeyRiskRadar = "fin-risk";
    public const string KeyOperatingLedger = "fin-operating-ledger";
    public const string KeyOperatingProfit = "fin-operating-profit";
    public const string KeyFinanceAudit = "fin-finance-audit";
    public const string KeyStockInbound = "inv-inbound";
    public const string KeyStockCheck = "inv-check";
    public const string KeyStockOutbound = "inv-outbound";
    public const string KeyStockLog = "inv-log";
    public const string KeyStockAnalysis = "inv-analysis";
    public const string KeySysUsers = "sys-user";
    public const string KeySysRoles = "sys-role";
    public const string KeySysPermissions = "sys-permission";
    public const string KeySysDict = "sys-dict";
    public const string KeySysCustomerDisplay = "sys-customer-display";
    public const string KeySysPrintConfig = "sys-print";
    public const string KeySysStrategy = "sys-strategy";
    public const string KeySysBackup = "sys-backup";
    public const string KeySysCloudSync = "sys-cloud";

    public static ObservableCollection<AdminMenuNode> Build(
        CurrentUserSession session,
        IReadOnlyList<SysPermissionView>? dbOverrides = null)
    {
        var all = CreateFullTree();
        var byKey = dbOverrides?
            .Where(x => !string.IsNullOrWhiteSpace(x.RouterPath))
            .GroupBy(x => x.RouterPath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var filtered = new List<(int Sort, int OrigIdx, AdminMenuNode Node)>();
        var idx = 0;
        foreach (var node in all)
        {
            var copy = FilterNode(node, session, byKey);
            if (copy is not null)
            {
                var sort = byKey is not null && byKey.TryGetValue(copy.Key, out var ov) ? ov.Sort : (idx < 2 ? idx - 100 : idx * 10);
                filtered.Add((sort, idx, copy));
            }
            idx++;
        }

        return new ObservableCollection<AdminMenuNode>(
            filtered.OrderBy(x => x.Sort).ThenBy(x => x.OrigIdx).Select(x => x.Node));
    }

    public static AdminMenuNode? FindByKey(IEnumerable<AdminMenuNode> nodes, string key)
    {
        foreach (var node in nodes)
        {
            if (string.Equals(node.Key, key, StringComparison.Ordinal))
            {
                return node;
            }

            var child = FindByKey(node.Children, key);
            if (child is not null)
            {
                return child;
            }
        }

        return null;
    }

    public static void ClearSelection(IEnumerable<AdminMenuNode> nodes)
    {
        foreach (var node in nodes)
        {
            node.IsSelected = false;
            node.IsActiveInRail = false;
            ClearSelection(node.Children);
        }
    }

    public static void MarkActiveRail(IEnumerable<AdminMenuNode> rootNodes, AdminMenuNode target)
    {
        foreach (var root in rootNodes)
        {
            root.IsActiveInRail = ReferenceEquals(root, target) || ContainsNode(root.Children, target);
        }
    }

    private static bool ContainsNode(IEnumerable<AdminMenuNode> nodes, AdminMenuNode target)
    {
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node, target) || ContainsNode(node.Children, target))
            {
                return true;
            }
        }

        return false;
    }

    private static AdminMenuNode? FilterNode(
        AdminMenuNode source,
        CurrentUserSession session,
        Dictionary<string, SysPermissionView>? byKey = null)
    {
        SysPermissionView? ov = null;
        if (byKey is not null && byKey.TryGetValue(source.Key, out var found))
        {
            ov = found;
            if (ov.Hidden)
            {
                return null;
            }
        }
        else if (string.Equals(source.Key, KeyPosReturn, StringComparison.Ordinal))
        {
            // 返回收银台默认隐藏（保留在权限管理中，管理员设为显示后即可出现在导航树）
            return null;
        }

        var displayTitle = ov is not null && !string.IsNullOrWhiteSpace(ov.PermissionName)
            ? ov.PermissionName
            : source.Title;

        if (source.Children.Count > 0)
        {
            var visibleChildren = new List<(int Sort, int Idx, AdminMenuNode Node)>();
            var cIdx = 0;
            foreach (var child in source.Children)
            {
                var filteredChild = FilterNode(child, session, byKey);
                if (filteredChild is not null)
                {
                    var childSort = byKey is not null && byKey.TryGetValue(filteredChild.Key, out var cov) ? cov.Sort : cIdx * 10;
                    visibleChildren.Add((childSort, cIdx, filteredChild));
                }
                cIdx++;
            }

            if (visibleChildren.Count == 0)
            {
                return null;
            }

            var group = new AdminMenuNode
            {
                Key = source.Key,
                Title = displayTitle,
                IconGlyph = source.IconGlyph,
                BreadcrumbPath = source.BreadcrumbPath,
                PlannedStage = source.PlannedStage,
                IsImplemented = source.IsImplemented,
                RequiredPermissions = source.RequiredPermissions,
                IsExpanded = source.IsExpanded
            };
            foreach (var child in visibleChildren.OrderBy(x => x.Sort).ThenBy(x => x.Idx))
            {
                group.Children.Add(child.Node);
            }

            return group;
        }

        if (!HasAnyAdminPermission(session, source.RequiredPermissions))
        {
            return null;
        }

        return new AdminMenuNode
        {
            Key = source.Key,
            Title = displayTitle,
            IconGlyph = source.IconGlyph,
            BreadcrumbPath = source.BreadcrumbPath,
            PlannedStage = source.PlannedStage,
            IsImplemented = source.IsImplemented,
            RequiredPermissions = source.RequiredPermissions
        };
    }

    private static bool HasAnyAdminPermission(CurrentUserSession session, IReadOnlyList<string> required)
    {
        if (session.AdminUser is null)
        {
            return false;
        }

        if (session.AdminUser.IsAdmin || required.Count == 0)
        {
            return true;
        }

        return required.Any(session.HasAdminPermission);
    }

    private static List<AdminMenuNode> CreateFullTree()
    {
        var memberPerms = new[] { PermissionCatalog.MemberView, PermissionCatalog.MemberAdd, PermissionCatalog.MemberEdit, PermissionCatalog.MemberDelete };
        var goodsPerms = new[] { PermissionCatalog.GoodsView, PermissionCatalog.GoodsEdit };
        var orderPerms = new[] { PermissionCatalog.OrderList, PermissionCatalog.OrderReturn };
        var userPerms = new[] { PermissionCatalog.UserView, PermissionCatalog.UserEdit, PermissionCatalog.UserResetPassword };
        var rolePerms = new[] { PermissionCatalog.RoleView, PermissionCatalog.RoleEdit };
        var storePerms = new[] { PermissionCatalog.StoreView, PermissionCatalog.StoreEdit };
        var backupPerms = new[] { PermissionCatalog.BackupCreate };

        var members = new AdminMenuNode
        {
            Key = "grp-ums",
            Title = "会员管理",
            IconGlyph = "👤",
            BreadcrumbPath = "首页 / 会员管理"
        };
        members.Children.Add(Leaf(KeyMemberProfile, "会员档案", "首页 / 会员管理 / 会员档案", "R3.3", true, memberPerms));
        members.Children.Add(Leaf(KeyMemberRank, "会员排行", "首页 / 会员管理 / 会员排行", "R3.3", true, memberPerms));
        members.Children.Add(Leaf(KeyMemberLog, "会员流水", "首页 / 会员管理 / 会员流水", "R3.3", true, memberPerms));
        members.Children.Add(Leaf(KeyMemberStatus, "会员状态", "首页 / 会员管理 / 会员状态", "R3.3", true, memberPerms));
        members.Children.Add(Leaf(KeyMemberBenefits, "会员权益", "首页 / 会员管理 / 会员权益", "R3.6", true, memberPerms));
        members.Children.Add(Leaf(KeyBenefitTiers, "权益档位", "首页 / 会员管理 / 权益档位", "R3.6", true, memberPerms));
        members.Children.Add(Leaf(KeyAmountPackages, "金额权益", "首页 / 会员管理 / 金额权益", "R3.6", true, memberPerms));

        var goods = new AdminMenuNode
        {
            Key = "grp-gms",
            Title = "商品管理",
            IconGlyph = "📦",
            BreadcrumbPath = "首页 / 商品管理"
        };
        goods.Children.Add(Leaf(KeyGoodsList, "商品档案", "首页 / 商品管理 / 商品档案", "R3.2", true, goodsPerms));
        goods.Children.Add(Leaf(KeyGoodsBrand, "品牌管理", "首页 / 商品管理 / 品牌管理", "R3.2", true, goodsPerms));
        goods.Children.Add(Leaf(KeyGoodsCombo, "套餐管理", "首页 / 商品管理 / 套餐管理", "R3.2", true, goodsPerms));

        var marketing = new AdminMenuNode
        {
            Key = "grp-oms",
            Title = "营销管理",
            IconGlyph = "🛒",
            BreadcrumbPath = "首页 / 营销管理"
        };
        marketing.Children.Add(Leaf(KeySalesOrders, "销售单据", "首页 / 营销管理 / 销售单据", "R3.5", true, orderPerms));
        marketing.Children.Add(Leaf(KeySalesOverview, "销售大盘", "首页 / 营销管理 / 销售大盘", "R3.8", true, orderPerms));
        marketing.Children.Add(Leaf(KeyMarketingBoard, "营销看板", "首页 / 营销管理 / 营销看板", "R3.7", true, orderPerms));
        marketing.Children.Add(Leaf(KeyCouponRules, "满减规则", "首页 / 营销管理 / 满减规则", "R3.7", true, orderPerms));

        var decision = new AdminMenuNode
        {
            Key = "grp-dec",
            Title = "决策看板",
            IconGlyph = "📊",
            BreadcrumbPath = "首页 / 决策看板"
        };
        decision.Children.Add(Leaf(KeyTrafficAnalysis, "客流分析", "首页 / 决策看板 / 客流分析", "R3.8", true, orderPerms));
        decision.Children.Add(Leaf(KeyTideAnalysis, "潮汐趋势", "首页 / 决策看板 / 潮汐趋势", "R3.8", true, orderPerms));
        decision.Children.Add(Leaf(KeyTurnoverWarning, "周转预警", "首页 / 决策看板 / 周转预警", "R3.4", true, goodsPerms));

        var finance = new AdminMenuNode
        {
            Key = "grp-fin",
            Title = "财务管理",
            IconGlyph = "💰",
            BreadcrumbPath = "首页 / 财务管理"
        };
        finance.Children.Add(Leaf(KeyFinanceToday, "财务总览", "首页 / 财务管理 / 财务总览", "FM-03", true, orderPerms));
        finance.Children.Add(Leaf(KeyShiftHandover, "交班对账", "首页 / 财务管理 / 交班对账", "FM-03", true, orderPerms));
        finance.Children.Add(Leaf(KeyPayChannelAnalysis, "资金流水", "首页 / 财务管理 / 资金流水", "FM-03", true, orderPerms));
        finance.Children.Add(Leaf(KeyPerformanceReport, "销售利润", "首页 / 财务管理 / 销售利润", "FM-04", true, orderPerms));
        finance.Children.Add(Leaf(KeyProfitBoard, "商品利润", "首页 / 财务管理 / 商品利润", "FM-05", true, orderPerms));
        finance.Children.Add(Leaf(KeyOperatingLedger, "经营收支", "首页 / 财务管理 / 经营收支", "FM-06", true, orderPerms));
        finance.Children.Add(Leaf(KeyOperatingProfit, "经营利润", "首页 / 财务管理 / 经营利润", "FM-07", true, orderPerms));
        finance.Children.Add(Leaf(KeyFinanceAudit, "财务审计", "首页 / 财务管理 / 财务审计", "FM-08", true, orderPerms));

        var inventory = new AdminMenuNode
        {
            Key = "grp-inv",
            Title = "库存管理",
            IconGlyph = "🏪",
            BreadcrumbPath = "首页 / 库存管理"
        };
        inventory.Children.Add(Leaf(KeyStockInbound, "采购入库", "首页 / 库存管理 / 采购入库", "R3.4", true, goodsPerms));
        inventory.Children.Add(Leaf(KeyStockCheck, "库存盘点", "首页 / 库存管理 / 库存盘点", "R3.4", true, goodsPerms));
        inventory.Children.Add(Leaf(KeyStockOutbound, "报损出库", "首页 / 库存管理 / 报损出库", "R3.4", true, goodsPerms));
        inventory.Children.Add(Leaf(KeyStockLog, "库存流水", "首页 / 库存管理 / 库存流水", "R3.4", true, goodsPerms));
        inventory.Children.Add(Leaf(KeyStockAnalysis, "进销报表", "首页 / 库存管理 / 进销报表", "R3.4", true, goodsPerms));

        var system = new AdminMenuNode
        {
            Key = "grp-sys",
            Title = "系统管理",
            IconGlyph = "⚙",
            BreadcrumbPath = "首页 / 系统管理"
        };
        system.Children.Add(Leaf(KeySysUsers, "用户管理", "首页 / 系统管理 / 用户管理", "R3.1", true, userPerms));
        system.Children.Add(Leaf(KeySysRoles, "角色管理", "首页 / 系统管理 / 角色管理", "R3.1", true, rolePerms));
        system.Children.Add(Leaf(KeySysPermissions, "权限管理", "首页 / 系统管理 / 权限管理", "R3.9", true, rolePerms));
        system.Children.Add(Leaf(KeySysDict, "字典管理", "首页 / 系统管理 / 字典管理", "R3.9", true, storePerms));
        system.Children.Add(Leaf(KeySysCustomerDisplay, "客显配置", "首页 / 系统管理 / 客显配置", "R3.9", true, storePerms));
        system.Children.Add(Leaf(KeySysPrintConfig, "打印配置", "首页 / 系统管理 / 打印配置", "R3.9", true, storePerms));
        system.Children.Add(Leaf(KeySysStrategy, "门店策略", "首页 / 系统管理 / 门店策略", "R3.9", true, storePerms));
        system.Children.Add(Leaf(KeySysBackup, "备份恢复", "首页 / 系统管理 / 备份恢复", "R3.9", true, backupPerms));
        system.Children.Add(Leaf(KeySysCloudSync, "云端同步", "首页 / 系统管理 / 云端同步", "R3.10", true, storePerms));

        return
        [
            new AdminMenuNode
            {
                Key = KeyDashboard,
                Title = "仪表盘",
                IconGlyph = "🏠",
                BreadcrumbPath = "首页 / 仪表盘",
                PlannedStage = "R3.8",
                IsImplemented = true
            },
            new AdminMenuNode
            {
                Key = KeyPosReturn,
                Title = "返回收银台",
                IconGlyph = "↩",
                BreadcrumbPath = "返回收银台",
                PlannedStage = "R3.5",
                IsImplemented = true
            },
            goods,
            inventory,
            members,
            marketing,
            finance,
            decision,
            system
        ];
    }

    private static AdminMenuNode Leaf(
        string key,
        string title,
        string breadcrumb,
        string stage,
        bool implemented,
        IReadOnlyList<string> perms) => new()
    {
        Key = key,
        Title = title,
        BreadcrumbPath = breadcrumb,
        PlannedStage = stage,
        IsImplemented = implemented,
        RequiredPermissions = perms
    };
}
