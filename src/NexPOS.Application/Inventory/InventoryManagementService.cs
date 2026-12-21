using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.Inventory;

/// <summary>
/// 库存用例：入库 / 盘点 / 报损 / 手工改库存（写 MANUAL 流水）/ 流水查询 / 进销存财报 / 周转预警。
/// 严格按 docs/P23_INVENTORY_MAPPING.md（D-022/D-024）1:1 复刻旧版行为。
/// </summary>
public sealed class InventoryManagementService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<InventoryManagementService> _logger;

    public InventoryManagementService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<InventoryManagementService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    // ---------- 商品查询（供 SmartGoodsSelector 使用，等价旧版 GET /pos/goods） ----------

    public Task<List<GoodsPickView>> SearchGoodsAsync(string keyword, CancellationToken ct = default)
    {
        var term = (keyword ?? string.Empty).Trim();
        return ReadAsync(async session =>
        {
            var products = await session.ListProductsAsync(ct);
            return products
                .Where(p => !p.IsCombo)
                .Where(p => term.Length == 0 ||
                    p.Barcode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (p.Pinyin ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (p.MnemonicCode ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => new GoodsPickView(p.Id, p.Barcode, p.Name, p.Unit, p.Size, p.Stock, p.PurchasePrice, p.SalePrice, p.AvgCostPrice))
                .ToList();
        }, ct);
    }

    // ---------- 库存单据（旧版 GmsInventoryDocServiceImpl.executeDoc） ----------

    public Task<string> InboundAsync(CreateInboundRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteDocAsync(InventoryDoc.TypeInbound, request.Lines, request.Remark, ct);
    }

    public Task<string> CheckAsync(CreateCheckRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteDocAsync(InventoryDoc.TypeCheck, request.Lines, request.Remark, ct);
    }

    public Task<string> OutboundAsync(CreateOutboundRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请务必填写报损原因（如：过期），方便日后查账");
        }

        return ExecuteDocAsync(InventoryDoc.TypeOutbound, request.Lines, request.Reason, ct);
    }

    /// <summary>
    /// 1:1 复刻 executeDoc：INBOUND 按 WMA 重算均价；CHECK 按差额覆盖；OUTBOUND 用 CAS 防负库存。
    /// 数量按旧版 (int) 截断，流水 afterQuantity 按 (int) 截断。
    /// </summary>
    private Task<string> ExecuteDocAsync(string docType, IReadOnlyList<InventoryLineInput> lines, string? remark, CancellationToken ct)
        => _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            if (lines is null || lines.Count == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "单据明细不能为空");
            }

            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var docNo = BuildDocNo(docType);
                var doc = InventoryDoc.Create(docNo, docType, CurrentOperator(), remark, DateTime.UtcNow);
                var items = new List<InventoryDocItem>();
                var logs = new List<StockLog>();
                var totalQty = 0;
                var totalAmount = 0m;

                foreach (var line in lines)
                {
                    var product = await session.FindProductByIdAsync(line.GoodsId, token)
                        ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"商品不存在，ID: {line.GoodsId}");

                    var preStockTrunc = (long)product.Stock;
                    var preAvg = product.AvgCostPrice;
                    int changeQty;
                    decimal actionCost;
                    long afterStockTrunc;

                    switch (docType)
                    {
                        case InventoryDoc.TypeInbound:
                            if (line.Qty <= 0)
                            {
                                continue;
                            }
                            if (line.CostPrice < 0m)
                            {
                                throw new BusinessException(BizErrorCode.ValidationFailed, "进价不能为负数");
                            }
                            changeQty = line.Qty;
                            actionCost = PosMath.RoundHalfUp(line.CostPrice, PosMath.MoneyScale);
                            product.ApplyInbound(changeQty, actionCost, DateTime.UtcNow);
                            afterStockTrunc = (long)product.Stock;
                            break;

                        case InventoryDoc.TypeOutbound:
                            if (line.Qty <= 0)
                            {
                                continue;
                            }
                            if (preStockTrunc < line.Qty)
                            {
                                throw new BusinessException(BizErrorCode.ValidationFailed, "当前库存不足，无法报损！");
                            }
                            var affected = await session.DeductStockAtomicallyAsync(line.GoodsId, line.Qty, token);
                            if (affected == 0)
                            {
                                throw new BusinessException(BizErrorCode.ValidationFailed, "当前库存不足，无法报损！");
                            }
                            // 旧版 CAS 后回读库存再强转 int；库存非负时 (int)after == (int)before - qty，等价且避免
                            // ExecuteUpdate 绕过变更跟踪导致 tracked 实体仍为旧值的问题。
                            afterStockTrunc = preStockTrunc - line.Qty;
                            changeQty = -line.Qty;
                            actionCost = preAvg;
                            break;

                        case InventoryDoc.TypeCheck:
                            changeQty = (int)(line.Qty - preStockTrunc);
                            if (changeQty == 0)
                            {
                                continue;
                            }
                            var target = PosMath.RoundHalfUp(line.Qty, PosMath.QuantityScale);
                            product.SetStockManually(target, DateTime.UtcNow);
                            afterStockTrunc = (long)product.Stock;
                            actionCost = preAvg;
                            break;

                        default:
                            throw new BusinessException(BizErrorCode.ValidationFailed, "不支持的单据类型。");
                    }

                    // 旧版 afterStock 回读或相加后强转 int；此处统一按 (long) 截断复刻。
                    items.Add(InventoryDocItem.Create(docNo, line.GoodsId, product.Name, product.Barcode,
                        changeQty, actionCost, preStockTrunc, afterStockTrunc, DateTime.UtcNow));

                    var impact = PosMath.RoundHalfUp(actionCost * changeQty, PosMath.MoneyScale);
                    logs.Add(StockLog.Create(line.GoodsId, product.Name, product.Barcode, docType,
                        changeQty, afterStockTrunc, docNo, remark, CurrentOperator(), actionCost, impact, DateTime.UtcNow));

                    totalQty += Math.Abs(changeQty);
                    totalAmount = PosMath.RoundHalfUp(totalAmount + impact, PosMath.MoneyScale);
                }

                if (items.Count == 0)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "单据无实质性数量变化，无需提交！");
                }

                doc.SetTotals(totalQty, totalAmount, DateTime.UtcNow);
                await session.AddInventoryDocAsync(doc, token);
                foreach (var item in items)
                {
                    await session.AddInventoryDocItemAsync(item, token);
                }
                foreach (var log in logs)
                {
                    await session.AddStockLogAsync(log, token);
                }

                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("库存单据已提交。DocNo={DocNo}, DocType={DocType}, Items={Items}", docNo, docType, items.Count);
                return docNo;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);

    /// <summary>D-024：手工改库存必须写 MANUAL 流水（不走红冲）。</summary>
    public Task ManualAdjustAsync(ManualAdjustRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsEdit);
        ArgumentNullException.ThrowIfNull(request);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var product = await session.FindProductByIdAsync(request.GoodsId, token)
                    ?? throw new BusinessException(BizErrorCode.ValidationFailed, $"商品不存在，ID: {request.GoodsId}");
                var preStock = product.Stock;
                product.SetStockManually(request.TargetStock, DateTime.UtcNow);
                var delta = PosMath.RoundHalfUp(product.Stock - preStock, PosMath.QuantityScale);
                var cost = product.AvgCostPrice;
                var orderNo = $"SG{DateTime.UtcNow:yyyyMMddHHmmss}";
                await session.AddStockLogAsync(StockLog.Create(
                    product.Id, product.Name, product.Barcode, InventoryDoc.TypeManual,
                    delta, (long)product.Stock, orderNo, request.Reason, CurrentOperator(), cost,
                    PosMath.RoundHalfUp(cost * delta, PosMath.MoneyScale), DateTime.UtcNow), token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("手工调整库存成功。GoodsId={GoodsId}, Delta={Delta}", product.Id, delta);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    // ---------- 流水查询（1:1 复刻：无权限校验） ----------

    public Task<List<StockLogView>> QueryStockLogsAsync(StockLogQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ReadAsync(async session =>
        {
            var logs = await session.ListStockLogsAsync(ct);
            var result = logs.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(query.Barcode))
            {
                result = result.Where(x => x.GoodsBarcode == query.Barcode.Trim());
            }
            if (!string.IsNullOrWhiteSpace(query.GoodsName))
            {
                result = result.Where(x => x.GoodsName.Contains(query.GoodsName.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(query.Type))
            {
                result = result.Where(x => x.Type == query.Type.Trim().ToUpperInvariant());
            }
            if (!string.IsNullOrWhiteSpace(query.OrderNo))
            {
                result = result.Where(x => (x.OrderNo ?? string.Empty).Contains(query.OrderNo.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            return result.OrderByDescending(x => x.CreatedAtUtc)
                .Select(x => new StockLogView(x.Id, x.GoodsId, x.GoodsName, x.GoodsBarcode, x.Type,
                    x.Quantity, x.AfterQuantity, x.OrderNo, x.Remark, x.Creator,
                    x.CostPriceSnapshot, x.ImpactAmount, x.CreatedAtUtc))
                .ToList();
        }, ct);
    }

    public Task<List<DocSummaryView>> QueryInventoryDocsAsync(CancellationToken ct = default)
        => ReadAsync(async session =>
        {
            var docs = await session.ListInventoryDocsAsync(ct);
            return docs.OrderByDescending(x => x.CreatedAtUtc)
                .Select(x => new DocSummaryView(x.DocNo, x.DocType, x.TotalQty, x.TotalAmount, x.Operator, x.Remark, x.CreatedAtUtc))
                .ToList();
        }, ct);

    // ---------- 进销存财报（1:1 复刻 GmsStockAnalysisServiceImpl） ----------

    public Task<StockAnalysisReportView> GetStockAnalysisReportAsync(StockAnalysisQuery query, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        ArgumentNullException.ThrowIfNull(query);
        return ReadAsync(async session =>
        {
            var start = (query.StartDate ?? DateTime.Today.AddDays(-29)).Date;
            var end = (query.EndDate ?? DateTime.Today).Date.AddDays(1).AddTicks(-1);
            var logs = await session.ListStockLogsAsync(ct);
            var products = await session.ListProductsAsync(ct);
            var productById = products.ToDictionary(x => x.Id);

            var filtered = logs.Where(x => x.CreatedAtUtc >= start.ToUniversalTime() && x.CreatedAtUtc <= end.ToUniversalTime());
            if (!string.IsNullOrWhiteSpace(query.Keyword))
            {
                var kw = query.Keyword.Trim();
                filtered = filtered.Where(x => x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    (x.GoodsBarcode ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase));
            }

            var rows = filtered.GroupBy(x => x.GoodsId).Select(g =>
            {
                var goodsName = g.Max(x => x.GoodsName) ?? string.Empty;
                var barcode = g.Max(x => x.GoodsBarcode ?? string.Empty) ?? string.Empty;
                var inbound = (int)Math.Abs(g.Where(x => x.Type == InventoryDoc.TypeInbound).Sum(x => Math.Abs(x.Quantity)));
                var returns = (int)Math.Abs(g.Where(x => x.Type == InventoryDoc.TypeReturn).Sum(x => Math.Abs(x.Quantity)));
                var sale = (int)Math.Abs(g.Where(x => x.Type == InventoryDoc.TypeSale).Sum(x => Math.Abs(x.Quantity)));
                var scrap = (int)Math.Abs(g.Where(x => x.Type == "SCRAP").Sum(x => Math.Abs(x.Quantity)));
                var check = (int)g.Where(x => x.Type == InventoryDoc.TypeCheck).Sum(x => x.Quantity);
                var net = (int)g.Sum(x => x.Quantity);
                var price = productById.TryGetValue(g.Key, out var p) ? p.PurchasePrice : 0m;
                var loss = PosMath.RoundHalfUp(price * (scrap + (check < 0 ? Math.Abs(check) : 0)), PosMath.MoneyScale);
                return new StockAnalysisRow(g.Key, goodsName, barcode, inbound, returns, sale, scrap, check, net, price, loss);
            }).OrderByDescending(x => x.NetChangeQty).ToList();

            return new StockAnalysisReportView(rows,
                rows.Sum(x => x.InboundQty), rows.Sum(x => x.ReturnQty), rows.Sum(x => x.SaleQty),
                rows.Sum(x => x.ScrapQty), rows.Sum(x => x.CheckQty), rows.Sum(x => x.NetChangeQty),
                PosMath.RoundHalfUp(rows.Sum(x => x.LossAmount), PosMath.MoneyScale));
        }, ct);
    }

    // ---------- 周转预警（1:1 复刻 GmsTurnoverServiceImpl） ----------

    public Task<TurnoverWarningView> GetTurnoverWarningsAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var view = await ComputeWarningsAsync(session, token);

            // 旧版 GmsTurnoverServiceImpl 在查询今日预警时静默保存快照，供趋势与高频黑榜使用。
            var today = DateTime.Today;
            var snapshots = await session.ListTurnoverWarningSnapshotsAsync(token);
            if (!snapshots.Any(x => x.SnapshotDate == today))
            {
                var topReplenish = string.Join(';', view.TopReplenish.Select(x => x.GoodsName));
                var topDead = string.Join(';', view.TopDeadStock.Select(x => x.GoodsName));
                await session.AddTurnoverWarningSnapshotAsync(
                    TurnoverWarningSnapshot.Create(today, view.Replenish.Count, view.DeadStock.Count,
                        topReplenish, topDead, DateTime.UtcNow), token);
                await session.SaveChangesAsync(token);
            }

            return view;
        }, ct);
    }

    /// <summary>近 30 天预警趋势与高频黑榜，按旧版 gms_turnover_warning_snapshot 口径。</summary>
    public Task<WarningTrendView> GetWarningTrendAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.GoodsView);
        return ReadAsync(async session =>
        {
            var today = DateTime.Today;
            var start = today.AddDays(-29);
            var snapshots = (await session.ListTurnoverWarningSnapshotsAsync(ct))
                .Where(x => x.SnapshotDate >= start && x.SnapshotDate <= today)
                .ToList();
            var dates = Enumerable.Range(0, 30).Select(i => start.AddDays(i)).ToList();
            var byDate = snapshots.ToDictionary(x => x.SnapshotDate);

            return new WarningTrendView(
                dates.Select(x => x.ToString("MM-dd")).ToList(),
                dates.Select(x => byDate.TryGetValue(x, out var s) ? s.ReplenishCount : 0).ToList(),
                dates.Select(x => byDate.TryGetValue(x, out var s) ? s.DeadStockCount : 0).ToList(),
                BuildTopFrequency(snapshots.SelectMany(x => SplitNames(x.TopReplenishGoods))),
                BuildTopFrequency(snapshots.SelectMany(x => SplitNames(x.TopDeadStockGoods))));
        }, ct);
    }

    private static async Task<TurnoverWarningView> ComputeWarningsAsync(IPersistenceSession session, CancellationToken ct)
    {
        var products = (await session.ListProductsAsync(ct))
            .Where(x => x.Status is Product.StatusSale or "SOLD_OUT" && !x.IsCombo)
            .ToList();
        var logs = await session.ListStockLogsAsync(ct);
        var today = DateTime.Today;
        var rows = new List<TurnoverWarningRow>();

        foreach (var p in products)
        {
            var sales30 = logs.Where(x => x.GoodsId == p.Id && x.Type == InventoryDoc.TypeSale &&
                    x.CreatedAtUtc >= today.AddDays(-30).ToUniversalTime())
                .Sum(x => Math.Max(0m, Math.Abs(x.Quantity)));
            var sales90 = logs.Where(x => x.GoodsId == p.Id && x.Type == InventoryDoc.TypeSale &&
                    x.CreatedAtUtc >= today.AddDays(-90).ToUniversalTime())
                .Sum(x => Math.Max(0m, Math.Abs(x.Quantity)));
            var lastSale = logs.Where(x => x.GoodsId == p.Id && x.Type == InventoryDoc.TypeSale)
                .Select(x => (DateTime?)x.CreatedAtUtc).Max();

            if (p.Stock > 0m && sales90 == 0m)
            {
                var deadDays = lastSale.HasValue ? (int)(today - lastSale.Value.Date).TotalDays : 999;
                if (deadDays >= 60)
                {
                    rows.Add(new TurnoverWarningRow(p.Id, p.Name, p.Stock, (int)sales30, (int)sales90,
                        lastSale, deadDays, "DEAD_STOCK", 0m));
                }
            }

            if (sales30 > 0m)
            {
                var velocity = (decimal)sales30 / 30m;
                var safety = velocity * 3m;
                if (p.Stock <= safety)
                {
                    var suggested = Math.Max(1m, Math.Ceiling(velocity * 14m - p.Stock));
                    rows.Add(new TurnoverWarningRow(p.Id, p.Name, p.Stock, (int)sales30, (int)sales90,
                        lastSale, 0, "REPLENISH", suggested));
                }
            }
        }

        var replenish = rows.Where(x => x.WarningType == "REPLENISH").OrderBy(x => x.CurrentStock).ToList();
        var dead = rows.Where(x => x.WarningType == "DEAD_STOCK").OrderByDescending(x => x.DeadDays).ToList();
        return new TurnoverWarningView(replenish, dead, replenish.Take(20).ToList(), dead.Take(20).ToList());
    }

    private static IEnumerable<string> SplitNames(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Array.Empty<string>()
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<string> BuildTopFrequency(IEnumerable<string> names)
        => names.GroupBy(x => x, StringComparer.Ordinal)
            .OrderByDescending(x => x.Count())
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .Take(20)
            .Select(x => $"{x.Key} ×{x.Count()}")
            .ToList();

    // ---------- 辅助 ----------

    private static string BuildDocNo(string docType)
        => $"{InventoryDoc.PrefixFor(docType)}{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(1000, 10000)}";

    private string? CurrentOperator() => _currentUser.Current?.Username;

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
