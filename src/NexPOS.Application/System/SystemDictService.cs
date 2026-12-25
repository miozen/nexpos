using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

public sealed record SysDictView(long Id, string DictName, string? DictDesc, int DetailCount);

public sealed record SysDictDetailView(long Id, string Dict, string Value, string CnDesc, string? EnDesc, int Sort, bool Hidden);

public sealed record UpsertSysDictRequest(long? Id, string DictName, string? DictDesc);

public sealed record UpsertSysDictDetailRequest(long? Id, string Dict, string Value, string CnDesc, string? EnDesc, int Sort, bool Hidden);

/// <summary>
/// 1:1 复刻旧版系统字典管理（sys_dict + sys_dict_detail）：
/// 支持运行期免改源码自由维护支付方式、支付子标签、会员类型、商品状态、订单状态等全部业务字典；
/// 维护 memberType 时自动与 member_level 表双向联动（含品牌/价格矩阵删除守卫）。
/// </summary>
public sealed class SystemDictService
{
    public const string DictMemberType = "memberType";
    public const string DictPaySubTag = "paySubTag";
    public const string DictPayMethod = "pos_payment_method";

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<SystemDictService> _logger;

    public SystemDictService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<SystemDictService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public async Task<List<SysDictView>> ListDictsAsync(string? keyword = null, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreView);
        await EnsureSeededAsync(ct);

        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var dicts = await session.ListSysDictsAsync(ct);
        var details = await session.ListSysDictDetailsAsync(null, ct);
        var countByDict = details.GroupBy(x => x.Dict, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var kw = (keyword ?? string.Empty).Trim();
        return dicts
            .Where(d => string.IsNullOrEmpty(kw) ||
                        d.DictName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                        (d.DictDesc ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Select(d => new SysDictView(d.Id, d.DictName, d.DictDesc, countByDict.GetValueOrDefault(d.DictName, 0)))
            .ToList();
    }

    public async Task<List<SysDictDetailView>> ListDetailsAsync(string dictName, string? keyword = null, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreView);
        await EnsureSeededAsync(ct);

        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        if (string.Equals(dictName, DictMemberType, StringComparison.OrdinalIgnoreCase))
        {
            await SyncMemberLevelsIntoDictIfMissingAsync(ct);
        }

        var items = await session.ListSysDictDetailsAsync(dictName, ct);
        var kw = (keyword ?? string.Empty).Trim();
        return items
            .Where(x => string.IsNullOrEmpty(kw) ||
                        x.Value.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                        x.CnDesc.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Select(x => new SysDictDetailView(x.Id, x.Dict, x.Value, x.CnDesc, x.EnDesc, x.Sort, x.Hidden))
            .ToList();
    }

    /// <summary>供收银台/财务分析读取有效字典键值映射（免改源码即时生效）。</summary>
    public async Task<Dictionary<string, string>> GetActiveMapAsync(string dictName, CancellationToken ct = default)
    {
        var ordered = await GetActiveOrderedAsync(dictName, ct);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in ordered)
        {
            map[code] = name;
        }
        return map;
    }

    /// <summary>按后台字典 Sort / Id 顺序返回启用项列表（保证前台收银渠道标签顺序与后台完全一致）。</summary>
    public async Task<List<(string Code, string Name)>> GetActiveOrderedAsync(string dictName, CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct);
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var items = await session.ListSysDictDetailsAsync(dictName, ct);
        return items
            .Where(x => !x.Hidden)
            .OrderBy(x => x.Sort)
            .ThenBy(x => x.Id)
            .Select(x => (x.Value, x.CnDesc))
            .ToList();
    }

    public Task<long> UpsertDictAsync(UpsertSysDictRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var name = (request.DictName ?? string.Empty).Trim();
                var dup = await session.FindSysDictByNameAsync(name, token);
                if (dup is not null && dup.Id != request.Id)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"字典名称「{name}」已存在。");
                }

                if (request.Id is > 0)
                {
                    var entity = await session.FindSysDictByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "字典不存在。");
                    var oldName = entity.DictName;
                    entity.Update(name, request.DictDesc, now);
                    if (!string.Equals(oldName, entity.DictName, StringComparison.Ordinal))
                    {
                        var details = await session.ListSysDictDetailsAsync(oldName, token);
                        foreach (var d in details)
                        {
                            var tracked = await session.FindSysDictDetailByIdAsync(d.Id, token);
                            tracked?.UpdateDictName(entity.DictName, now);
                        }
                    }
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entity.Id;
                }

                var created = SysDict.Create(name, request.DictDesc, now);
                await session.AddSysDictAsync(created, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("新增系统字典：{DictName}", created.DictName);
                return created.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task DeleteDictAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var entity = await session.FindSysDictByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "字典不存在。");
                if (string.Equals(entity.DictName, DictMemberType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "「memberType（会员类型）」与品牌价格矩阵关联，不可删除整个字典，可维护其下属字典项。");
                }

                await session.RemoveSysDictDetailsByDictAsync(entity.DictName, token);
                await session.RemoveSysDictAsync(entity, token);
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

    public Task<long> UpsertDetailAsync(UpsertSysDictDetailRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var dictName = (request.Dict ?? string.Empty).Trim();
                var value = (request.Value ?? string.Empty).Trim();
                var existingList = await session.ListSysDictDetailsAsync(dictName, token);
                if (existingList.Any(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase) && x.Id != request.Id))
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, $"字典「{dictName}」下已存在字典值「{value}」。");
                }

                long resultId;
                if (request.Id is > 0)
                {
                    var detail = await session.FindSysDictDetailByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "字典详情不存在。");
                    detail.Update(value, request.CnDesc, request.EnDesc, request.Sort, request.Hidden, now);
                    resultId = detail.Id;
                }
                else
                {
                    var created = SysDictDetail.Create(dictName, value, request.CnDesc, request.EnDesc, request.Sort, request.Hidden, now);
                    await session.AddSysDictDetailAsync(created, token);
                    await session.SaveChangesAsync(token);
                    resultId = created.Id;
                }

                // 双向联动 member_level（当维护 memberType 字典时）
                if (string.Equals(dictName, DictMemberType, StringComparison.OrdinalIgnoreCase))
                {
                    var code = value.ToUpperInvariant();
                    var level = await session.FindMemberLevelByCodeAsync(code, token);
                    if (level is not null)
                    {
                        level.Update(code, request.CnDesc.Trim(), request.Sort, !request.Hidden, now);
                    }
                    else
                    {
                        await session.AddMemberLevelAsync(MemberLevel.Create(code, request.CnDesc.Trim(), request.Sort, !request.Hidden, now), token);
                    }
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                return resultId;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task DeleteDetailAsync(long id, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var detail = await session.FindSysDictDetailByIdAsync(id, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, "字典详情不存在。");

                if (string.Equals(detail.Dict, DictMemberType, StringComparison.OrdinalIgnoreCase))
                {
                    var code = detail.Value.Trim().ToUpperInvariant();
                    var brands = await session.ListProductBrandsAsync(token);
                    if (brands.Any(b => b.GetOpenLevels().Contains(code, StringComparer.OrdinalIgnoreCase)))
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "该会员等级已被品牌开放，不能删除。");
                    }

                    var prices = await session.ListSkuLevelPricesAsync(token);
                    if (prices.Any(p => string.Equals(p.LevelCode, code, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new BusinessException(BizErrorCode.ValidationFailed, "该会员等级已有商品价格矩阵配置，不能删除。");
                    }

                    var level = await session.FindMemberLevelByCodeAsync(code, token);
                    if (level is not null)
                    {
                        await session.RemoveMemberLevelAsync(level, token);
                    }
                }

                await session.RemoveSysDictDetailAsync(detail, token);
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

    private async Task EnsureSeededAsync(CancellationToken ct)
    {
        await using (var check = await _sessionFactory.CreateSessionAsync(ct))
        {
            var existing = await check.ListSysDictsAsync(ct);
            if (existing.Count > 0) return;
        }

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            if ((await session.ListSysDictsAsync(token)).Count > 0) return;

            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var seedDicts = new (string Name, string Desc, (string Val, string Cn, int Sort)[] Items)[]
                {
                    (DictPayMethod, "支付方式", [
                        ("BALANCE", "会员余额", 1),
                        ("AGGREGATE", "聚合扫码", 2),
                        ("CASH", "现金支付", 3)
                    ]),
                    (DictPaySubTag, "支付子标签（可自由增减）", [
                        ("WECHAT", "微信支付", 1),
                        ("ALIPAY", "支付宝", 2),
                        ("NONGXIN", "农信扫码", 3),
                        ("ABC", "农行扫码", 4),
                        ("WEIDIAN", "微店支付", 5)
                    ]),
                    (DictMemberType, "会员类型 / 品牌会员等级（与品牌策略联动）", []),
                    ("goodsStatus", "商品状态", [
                        ("SALE", "在售", 1),
                        ("SOLD_OUT", "售罄", 2),
                        ("UN_SHELVE", "下架", 3)
                    ]),
                    ("orderStatus", "订单状态", [
                        ("PAID", "已支付", 1),
                        ("PARTIAL_REFUNDED", "部分退货", 2),
                        ("RETURN", "已退单", 3)
                    ]),
                    ("permissionType", "权限资源类型", [
                        ("DIR", "目录", 1),
                        ("MENU", "菜单", 2),
                        ("BUTTON", "按钮", 3)
                    ])
                };

                foreach (var (name, desc, items) in seedDicts)
                {
                    await session.AddSysDictAsync(SysDict.Create(name, desc, now), token);
                    foreach (var (val, cn, sort) in items)
                    {
                        await session.AddSysDictDetailAsync(SysDictDetail.Create(name, val, cn, null, sort, false, now), token);
                    }
                }

                // 将现有 member_level 同步导入 memberType 字典
                var levels = await session.ListMemberLevelsAsync(token);
                foreach (var lv in levels)
                {
                    await session.AddSysDictDetailAsync(
                        SysDictDetail.Create(DictMemberType, lv.LevelCode, lv.DisplayName, null, lv.SortOrder, !lv.Enabled, now), token);
                }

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

    private async Task SyncMemberLevelsIntoDictIfMissingAsync(CancellationToken ct)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var levels = await session.ListMemberLevelsAsync(token);
            var details = await session.ListSysDictDetailsAsync(DictMemberType, token);
            var existingCodes = details.Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = levels.Where(lv => !existingCodes.Contains(lv.LevelCode)).ToList();
            if (missing.Count == 0) return;

            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                foreach (var lv in missing)
                {
                    await session.AddSysDictDetailAsync(
                        SysDictDetail.Create(DictMemberType, lv.LevelCode, lv.DisplayName, null, lv.SortOrder, !lv.Enabled, now), token);
                }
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
}
