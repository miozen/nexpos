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

/// <summary>EfPersistenceSession 分部实现：库存单据、流水、周转预警快照与原子库存增减。</summary>
internal sealed partial class EfPersistenceSession
{
    // ---- P2.3 库存 / 盘点 / 流水 ----

    public Task<List<InventoryDoc>> ListInventoryDocsAsync(CancellationToken ct = default)
        => _dbContext.InventoryDocs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddInventoryDocAsync(InventoryDoc doc, CancellationToken ct = default)
        => await _dbContext.InventoryDocs.AddAsync(doc, ct);

    public Task<List<InventoryDocItem>> ListInventoryDocItemsAsync(CancellationToken ct = default)
        => _dbContext.InventoryDocItems.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddInventoryDocItemAsync(InventoryDocItem item, CancellationToken ct = default)
        => await _dbContext.InventoryDocItems.AddAsync(item, ct);

    public Task<List<StockLog>> ListStockLogsAsync(CancellationToken ct = default)
        => _dbContext.StockLogs.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);

    public async Task AddStockLogAsync(StockLog log, CancellationToken ct = default)
        => await _dbContext.StockLogs.AddAsync(log, ct);

    public Task<List<TurnoverWarningSnapshot>> ListTurnoverWarningSnapshotsAsync(CancellationToken ct = default)
        => _dbContext.TurnoverWarningSnapshots.AsNoTracking().OrderBy(x => x.SnapshotDate).ToListAsync(ct);

    public async Task AddTurnoverWarningSnapshotAsync(TurnoverWarningSnapshot snapshot, CancellationToken ct = default)
        => await _dbContext.TurnoverWarningSnapshots.AddAsync(snapshot, ct);

    public Task<int> DeductStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(qty, PosMath.QuantityScale);
        if (scaled <= 0m)
        {
            return Task.FromResult(0);
        }
        var nowUtc = DateTime.UtcNow;
        return _dbContext.Products
            .Where(x => x.Id == goodsId && x.Stock >= scaled)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Stock, x => x.Stock - scaled)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<int> AddStockAtomicallyAsync(long goodsId, decimal qty, CancellationToken ct = default)
    {
        var scaled = PosMath.RoundHalfUp(qty, PosMath.QuantityScale);
        if (scaled <= 0m)
        {
            return Task.FromResult(0);
        }
        var nowUtc = DateTime.UtcNow;
        return _dbContext.Products
            .Where(x => x.Id == goodsId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Stock, x => x.Stock + scaled)
                .SetProperty(x => x.UpdatedAtUtc, nowUtc), ct);
    }

    public Task<int> AdjustProductSalesAtomicallyAsync(long goodsId, long delta, CancellationToken ct = default)
    {
        if (delta == 0)
        {
            return Task.FromResult(0);
        }

        return _dbContext.Products
            .Where(x => x.Id == goodsId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Sales, x => x.Sales + delta < 0 ? 0 : x.Sales + delta), ct);
    }

    public Task<TurnoverWarningSnapshot?> FindTurnoverWarningSnapshotByDateAsync(DateTime snapshotDate, CancellationToken ct = default)
    {
        var date = snapshotDate.Date;
        return _dbContext.TurnoverWarningSnapshots.FirstOrDefaultAsync(x => x.SnapshotDate == date, ct);
    }

}