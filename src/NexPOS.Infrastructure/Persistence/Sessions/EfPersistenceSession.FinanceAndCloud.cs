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

/// <summary>EfPersistenceSession 分部实现：云同步 Outbox/配置、经营收支账本与加密云备份配置。</summary>
internal sealed partial class EfPersistenceSession
{
    public Task<CloudMemberSyncConfig?> FindCloudSyncConfigAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncConfigs.FirstOrDefaultAsync(x => x.Id == CloudMemberSyncConfig.SingletonId, ct);

    public async Task AddCloudSyncConfigAsync(CloudMemberSyncConfig config, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncConfigs.AddAsync(config, ct);

    public Task<CloudMemberSyncBootstrap?> FindCloudSyncBootstrapAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncBootstraps.FirstOrDefaultAsync(x => x.Id == CloudMemberSyncBootstrap.SingletonId, ct);

    public async Task AddCloudSyncBootstrapAsync(CloudMemberSyncBootstrap bootstrap, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncBootstraps.AddAsync(bootstrap, ct);

    public Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByMemberIdAsync(long memberId, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.MemberId == memberId, ct);

    public Task<CloudMemberSyncOutbox?> FindCloudSyncOutboxByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddCloudSyncOutboxAsync(CloudMemberSyncOutbox outbox, CancellationToken ct = default)
        => await _dbContext.CloudMemberSyncOutboxes.AddAsync(outbox, ct);

    public Task<List<CloudMemberSyncOutbox>> ListDueCloudSyncOutboxesAsync(DateTime utcNow, int limit, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes
            .Where(x => (x.Status == CloudMemberSyncOutbox.StatusPending || x.Status == CloudMemberSyncOutbox.StatusFailed)
                        && x.NextRetryAt <= utcNow)
            .OrderBy(x => x.Id)
            .Take(limit)
            .ToListAsync(ct);

    public Task<List<CloudMemberSyncOutbox>> ListExpiredProcessingCloudSyncOutboxesAsync(DateTime expiredBeforeUtc, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes
            .Where(x => x.Status == CloudMemberSyncOutbox.StatusProcessing
                        && (x.ProcessingAt == null || x.ProcessingAt < expiredBeforeUtc))
            .ToListAsync(ct);

    public Task<List<CloudMemberSyncOutbox>> ListRecentCloudSyncOutboxesAsync(string? statusFilter, int limit, CancellationToken ct = default)
    {
        var query = _dbContext.CloudMemberSyncOutboxes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var normalized = statusFilter.Trim().ToUpperInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        return query
            .OrderByDescending(x => x.UpdateTime)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);
    }

    public async Task<(List<CloudMemberSyncOutbox> Items, int TotalCount)> QueryCloudSyncOutboxesPageAsync(
        string? statusFilter,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var query = _dbContext.CloudMemberSyncOutboxes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var normalized = statusFilter.Trim().ToUpperInvariant();
            query = query.Where(x => x.Status == normalized);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            var matchedMemberIds = await _dbContext.Members.AsNoTracking()
                .Where(m => m.Name.Contains(kw) || m.Phone.Contains(kw) || m.Code.Contains(kw))
                .Select(m => m.Id)
                .ToListAsync(ct);

            var hasLong = long.TryParse(kw, out var parsedMemberId);
            query = query.Where(x =>
                matchedMemberIds.Contains(x.MemberId)
                || (hasLong && x.MemberId == parsedMemberId)
                || (x.LastError != null && x.LastError.Contains(kw)));
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(x => x.UpdateTime)
            .ThenByDescending(x => x.Id)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<long> CountCloudSyncOutboxByStatusAsync(string status, CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.AsNoTracking().LongCountAsync(x => x.Status == status, ct);

    public Task<DateTime?> FindLastCloudSyncSentAtAsync(CancellationToken ct = default)
        => _dbContext.CloudMemberSyncOutboxes.AsNoTracking()
            .Where(x => x.SentAt != null)
            .OrderByDescending(x => x.SentAt)
            .Select(x => x.SentAt)
            .FirstOrDefaultAsync(ct);

    public Task<List<MemberProfile>> ListMembersForCloudSyncChunkAsync(long cursorMemberId, bool includeDeleted, int limit, CancellationToken ct = default)
    {
        var query = _dbContext.Members.AsNoTracking().Where(x => x.Id > cursorMemberId);
        if (!includeDeleted)
        {
            query = query.Where(x => !x.Deleted);
        }

        return query.OrderBy(x => x.Id).Take(limit).ToListAsync(ct);
    }

    public async Task MarkCloudSyncOutboxAsync(long memberId, string operation, DateTime utcNow, CancellationToken ct = default)
    {
        if (memberId <= 0)
        {
            return;
        }

        // First check local tracked entities so multiple marks in the same transaction coalesce cleanly.
        var local = _dbContext.CloudMemberSyncOutboxes.Local.FirstOrDefault(x => x.MemberId == memberId);
        var existing = local ?? await _dbContext.CloudMemberSyncOutboxes.FirstOrDefaultAsync(x => x.MemberId == memberId, ct);
        if (existing is null)
        {
            await _dbContext.CloudMemberSyncOutboxes.AddAsync(CloudMemberSyncOutbox.Create(memberId, operation, utcNow), ct);
        }
        else
        {
            existing.MarkLatest(operation, utcNow);
        }
    }

    // ==================== FM-06 轻量化经营收支管理 ====================

    public Task<List<OperatingCategory>> ListOperatingCategoriesAsync(CancellationToken ct = default)
        => _dbContext.OperatingCategories.AsNoTracking()
            .OrderBy(x => x.Direction)
            .ThenBy(x => x.Sort)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

    public Task<OperatingCategory?> FindOperatingCategoryByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.OperatingCategories.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default)
        => await _dbContext.OperatingCategories.AddAsync(category, ct);

    public Task RemoveOperatingCategoryAsync(OperatingCategory category, CancellationToken ct = default)
    {
        _dbContext.OperatingCategories.Remove(category);
        return Task.CompletedTask;
    }

    public Task<List<OperatingEntry>> ListOperatingEntriesAsync(
        DateTime? startDate = null,
        DateTime? endDate = null,
        string? direction = null,
        long? categoryId = null,
        CancellationToken ct = default)
    {
        var query = _dbContext.OperatingEntries.AsNoTracking().AsQueryable();
        if (startDate.HasValue)
        {
            var s = startDate.Value.Date;
            query = query.Where(x => x.BusinessDate >= s);
        }
        if (endDate.HasValue)
        {
            var e = endDate.Value.Date;
            query = query.Where(x => x.BusinessDate <= e);
        }
        if (!string.IsNullOrWhiteSpace(direction))
        {
            var d = direction.Trim().ToUpperInvariant();
            query = query.Where(x => x.Direction == d);
        }
        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(x => x.CategoryId == categoryId.Value);
        }
        return query.OrderByDescending(x => x.BusinessDate).ThenByDescending(x => x.Id).ToListAsync(ct);
    }

    public Task<OperatingEntry?> FindOperatingEntryByIdAsync(long id, CancellationToken ct = default)
        => _dbContext.OperatingEntries.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task AddOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default)
        => await _dbContext.OperatingEntries.AddAsync(entry, ct);

    public Task RemoveOperatingEntryAsync(OperatingEntry entry, CancellationToken ct = default)
    {
        _dbContext.OperatingEntries.Remove(entry);
        return Task.CompletedTask;
    }

    public Task<CloudBackupConfig?> FindCloudBackupConfigAsync(CancellationToken ct = default)
        => _dbContext.CloudBackupConfigs.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    public async Task AddCloudBackupConfigAsync(CloudBackupConfig config, CancellationToken ct = default)
        => await _dbContext.CloudBackupConfigs.AddAsync(config, ct);

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }

        await _dbContext.DisposeAsync();
    }
}