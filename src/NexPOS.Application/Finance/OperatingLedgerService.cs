using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Finance;

public sealed record OperatingCategoryDto(
    long Id,
    string Name,
    string Direction,
    bool IsSystem,
    bool IsFixedMonthly,
    int Sort,
    bool Enabled);

public sealed record SaveOperatingCategoryRequest(
    long? Id,
    string Name,
    string Direction,
    bool IsFixedMonthly,
    int Sort,
    bool Enabled);

public sealed record OperatingEntryDto(
    long Id,
    DateTime BusinessDate,
    string Direction,
    long CategoryId,
    string CategoryName,
    decimal Amount,
    string PayMethod,
    string Summary,
    string? Remark,
    string OperatorName,
    DateTime CreatedAtUtc);

public sealed record SaveOperatingEntryRequest(
    long? Id,
    DateTime BusinessDate,
    string Direction,
    long CategoryId,
    decimal Amount,
    string PayMethod,
    string Summary,
    string? Remark);

public sealed record OperatingLedgerSummaryDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal OtherIncome,
    decimal OperatingExpense,
    decimal NetOtherOperating,
    IReadOnlyList<OperatingEntryDto> Entries);

/// <summary>
/// FM-06 轻量化经营收支管理服务（内置 3 项经营收入 + 9 项经营费用分类，支持自定义分类、CRUD 与一键复制上月固定费用）。
/// </summary>
public sealed class OperatingLedgerService
{
    private static readonly (string Direction, string Name, bool IsFixedMonthly, int Sort)[] DefaultCategories =
    [
        (OperatingCategory.DirectionIncome, "经营补贴", false, 10),
        (OperatingCategory.DirectionIncome, "服务收入", false, 20),
        (OperatingCategory.DirectionIncome, "其他经营收入", false, 30),
        (OperatingCategory.DirectionExpense, "房租物业", true, 10),
        (OperatingCategory.DirectionExpense, "人工工资", true, 20),
        (OperatingCategory.DirectionExpense, "水电通信", true, 30),
        (OperatingCategory.DirectionExpense, "物流运输", false, 40),
        (OperatingCategory.DirectionExpense, "营销推广", false, 50),
        (OperatingCategory.DirectionExpense, "支付手续费", false, 60),
        (OperatingCategory.DirectionExpense, "办公耗材", false, 70),
        (OperatingCategory.DirectionExpense, "维修维护", false, 80),
        (OperatingCategory.DirectionExpense, "其他经营费用", false, 90)
    ];

    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;

    public OperatingLedgerService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
    }

    public async Task EnsureDefaultCategoriesAsync(CancellationToken ct = default)
    {
        await using var probe = await _sessionFactory.CreateSessionAsync(ct);
        var existing = await probe.ListOperatingCategoriesAsync(ct);
        if (existing.Count > 0)
        {
            return;
        }

        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var current = await session.ListOperatingCategoriesAsync(token);
            if (current.Count > 0)
            {
                return;
            }

            var nowUtc = DateTime.UtcNow;
            await session.BeginTransactionAsync(token);
            try
            {
                foreach (var (dir, name, isFixed, sort) in DefaultCategories)
                {
                    await session.AddOperatingCategoryAsync(
                        OperatingCategory.Create(name, dir, isSystem: true, isFixedMonthly: isFixed, sort, nowUtc), token);
                }
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }

    public async Task<List<OperatingCategoryDto>> ListCategoriesAsync(string? direction = null, bool enabledOnly = false, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        await EnsureDefaultCategoriesAsync(ct);

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var all = await db.ListOperatingCategoriesAsync(ct);
        if (!string.IsNullOrWhiteSpace(direction))
        {
            var dir = direction.Trim().ToUpperInvariant();
            all = all.Where(x => string.Equals(x.Direction, dir, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (enabledOnly)
        {
            all = all.Where(x => x.Enabled).ToList();
        }
        return all.Select(x => new OperatingCategoryDto(
            x.Id, x.Name, x.Direction, x.IsSystem, x.IsFixedMonthly, x.Sort, x.Enabled)).ToList();
    }

    public Task<long> SaveCategoryAsync(SaveOperatingCategoryRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var all = await session.ListOperatingCategoriesAsync(token);
            var dir = OperatingCategory.NormalizeDirection(request.Direction);
            var cleanName = (request.Name ?? string.Empty).Trim();

            var duplicate = all.Any(x =>
                x.Id != (request.Id ?? 0) &&
                string.Equals(x.Direction, dir, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"同类型下已存在名为「{cleanName}」的分类。");
            }

            var nowUtc = DateTime.UtcNow;
            await session.BeginTransactionAsync(token);
            try
            {
                if (request.Id is > 0)
                {
                    var entity = await session.FindOperatingCategoryByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "收支分类不存在。");
                    entity.Update(cleanName, request.IsFixedMonthly, request.Sort, request.Enabled, nowUtc);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entity.Id;
                }
                else
                {
                    var entity = OperatingCategory.Create(cleanName, dir, isSystem: false, request.IsFixedMonthly, request.Sort, nowUtc);
                    await session.AddOperatingCategoryAsync(entity, token);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entity.Id;
                }
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }

    public Task DeleteCategoryAsync(long categoryId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var entity = await session.FindOperatingCategoryByIdAsync(categoryId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "收支分类不存在。");
            if (entity.IsSystem)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "系统内置分类不允许删除，可停用或新增自定义分类。");
            }

            var used = await session.ListOperatingEntriesAsync(categoryId: categoryId, ct: token);
            if (used.Count > 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"该分类下已有 {used.Count} 条收支记录，禁止删除。");
            }

            await session.BeginTransactionAsync(token);
            try
            {
                await session.RemoveOperatingCategoryAsync(entity, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }

    public async Task<OperatingLedgerSummaryDto> QueryEntriesAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        string? direction = null,
        long? categoryId = null,
        string? keyword = null,
        CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        await EnsureDefaultCategoriesAsync(ct);

        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var entries = await db.ListOperatingEntriesAsync(startDay, endDay, direction, categoryId, ct);
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            entries = entries.Where(x =>
                x.Summary.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.CategoryName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.Remark) && x.Remark.Contains(kw, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var income = PosMath.RoundHalfUp(entries.Where(x => x.Direction == OperatingCategory.DirectionIncome).Sum(x => x.Amount));
        var expense = PosMath.RoundHalfUp(entries.Where(x => x.Direction == OperatingCategory.DirectionExpense).Sum(x => x.Amount));
        var net = PosMath.RoundHalfUp(income - expense);

        return new OperatingLedgerSummaryDto(
            startDay,
            endDay,
            income,
            expense,
            net,
            entries.Select(x => new OperatingEntryDto(
                x.Id, x.BusinessDate, x.Direction, x.CategoryId, x.CategoryName,
                x.Amount, x.PayMethod, x.Summary, x.Remark, x.OperatorName, x.CreatedAtUtc)).ToList());
    }

    public Task<long> SaveEntryAsync(SaveOperatingEntryRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        ArgumentNullException.ThrowIfNull(request);
        var operatorName = _currentUser.Current?.Username ?? "System";

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var cat = await session.FindOperatingCategoryByIdAsync(request.CategoryId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "所选收支分类不存在。");
            var dir = OperatingCategory.NormalizeDirection(request.Direction);
            if (!string.Equals(cat.Direction, dir, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"分类「{cat.Name}」与所选收支类型不匹配。");
            }

            var nowUtc = DateTime.UtcNow;
            await session.BeginTransactionAsync(token);
            try
            {
                if (request.Id is > 0)
                {
                    var entry = await session.FindOperatingEntryByIdAsync(request.Id.Value, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, "经营收支记录不存在。");
                    entry.Update(request.BusinessDate, dir, cat.Id, cat.Name, request.Amount,
                        request.PayMethod, request.Summary, request.Remark, nowUtc);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entry.Id;
                }
                else
                {
                    var entry = OperatingEntry.Create(request.BusinessDate, dir, cat.Id, cat.Name, request.Amount,
                        request.PayMethod, request.Summary, request.Remark, operatorName, nowUtc);
                    await session.AddOperatingEntryAsync(entry, token);
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                    return entry.Id;
                }
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }

    public Task DeleteEntryAsync(long entryId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var entry = await session.FindOperatingEntryByIdAsync(entryId, token)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "经营收支记录不存在。");

            await session.BeginTransactionAsync(token);
            try
            {
                await session.RemoveOperatingEntryAsync(entry, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }

    /// <summary>
    /// 一键复制上月固定费用到目标月份（如房租物业、人工工资、水电通信），避免每月重复录入。
    /// 若目标月份已存在同分类的固定费用则自动跳过，返回新复制条数。
    /// </summary>
    public async Task<int> CopyPreviousMonthFixedExpensesAsync(DateTime targetMonthLocal, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        await EnsureDefaultCategoriesAsync(ct);
        var operatorName = _currentUser.Current?.Username ?? "System";

        var targetStart = new DateTime(targetMonthLocal.Year, targetMonthLocal.Month, 1);
        var targetEnd = targetStart.AddMonths(1).AddDays(-1);
        var prevStart = targetStart.AddMonths(-1);
        var prevEnd = targetStart.AddDays(-1);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var categories = await session.ListOperatingCategoriesAsync(token);
            var fixedCatIds = categories
                .Where(c => c.Direction == OperatingCategory.DirectionExpense && c.IsFixedMonthly && c.Enabled)
                .Select(c => c.Id)
                .ToHashSet();
            if (fixedCatIds.Count == 0)
            {
                return 0;
            }

            var prevEntries = await session.ListOperatingEntriesAsync(prevStart, prevEnd, OperatingCategory.DirectionExpense, null, token);
            var prevFixed = prevEntries.Where(x => fixedCatIds.Contains(x.CategoryId)).ToList();
            if (prevFixed.Count == 0)
            {
                return 0;
            }

            var existingTarget = await session.ListOperatingEntriesAsync(targetStart, targetEnd, OperatingCategory.DirectionExpense, null, token);
            var existingTargetCatIds = existingTarget.Select(x => x.CategoryId).ToHashSet();

            var nowUtc = DateTime.UtcNow;
            var copied = 0;
            await session.BeginTransactionAsync(token);
            try
            {
                foreach (var src in prevFixed)
                {
                    if (existingTargetCatIds.Contains(src.CategoryId))
                    {
                        continue;
                    }

                    var day = Math.Min(src.BusinessDate.Day, DateTime.DaysInMonth(targetStart.Year, targetStart.Month));
                    var newDate = new DateTime(targetStart.Year, targetStart.Month, day);
                    var newSummary = src.Summary.Replace($"{prevStart.Month}月", $"{targetStart.Month}月", StringComparison.Ordinal);
                    await session.AddOperatingEntryAsync(OperatingEntry.Create(
                        newDate,
                        OperatingCategory.DirectionExpense,
                        src.CategoryId,
                        src.CategoryName,
                        src.Amount,
                        src.PayMethod,
                        newSummary,
                        string.IsNullOrWhiteSpace(src.Remark) ? "由上月固定费用复制" : src.Remark,
                        operatorName,
                        nowUtc), token);
                    copied++;
                }

                if (copied > 0)
                {
                    await session.SaveChangesAsync(token);
                    await session.CommitAsync(token);
                }
                else
                {
                    await session.RollbackAsync(token);
                }

                return copied;
            }
            catch
            {
                await session.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);
    }
}
