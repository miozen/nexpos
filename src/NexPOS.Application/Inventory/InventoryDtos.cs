namespace NexPOS.Application.Inventory;

/// <summary>单据明细输入：qty 为 int（旧版语义），报损 qty 为正数，盘点 qty 为货架实际数。</summary>
public sealed record InventoryLineInput(long GoodsId, int Qty, decimal CostPrice);

public sealed record CreateInboundRequest(IReadOnlyList<InventoryLineInput> Lines, string? Remark);
public sealed record CreateCheckRequest(IReadOnlyList<InventoryLineInput> Lines, string? Remark);
public sealed record CreateOutboundRequest(IReadOnlyList<InventoryLineInput> Lines, string? Reason);
public sealed record ManualAdjustRequest(long GoodsId, decimal TargetStock, string? Reason);

public sealed record GoodsPickView(
    long Id,
    string Barcode,
    string Name,
    string? Unit,
    string? Size,
    decimal Stock,
    decimal PurchasePrice,
    decimal SalePrice,
    decimal AvgCostPrice);

public sealed record StockLogView(
    long Id,
    long GoodsId,
    string GoodsName,
    string? GoodsBarcode,
    string Type,
    decimal Quantity,
    decimal AfterQuantity,
    string? OrderNo,
    string? Remark,
    string? Creator,
    decimal CostPriceSnapshot,
    decimal ImpactAmount,
    DateTime CreatedAtUtc);

public sealed record StockLogQuery(
    string? Barcode = null,
    string? GoodsName = null,
    string? Type = null,
    string? OrderNo = null);

public sealed record DocSummaryView(
    string DocNo,
    string DocType,
    int TotalQty,
    decimal TotalAmount,
    string? Operator,
    string? Remark,
    DateTime CreatedAtUtc);

/// <summary>进销存财报行（1:1 复刻 StockAnalysisReportVO）。</summary>
public sealed record StockAnalysisRow(
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    int InboundQty,
    int ReturnQty,
    int SaleQty,
    int ScrapQty,
    int CheckQty,
    int NetChangeQty,
    decimal PurchasePrice,
    decimal LossAmount);

public sealed record StockAnalysisQuery(DateTime? StartDate = null, DateTime? EndDate = null, string? Keyword = null);

public sealed record StockAnalysisReportView(
    IReadOnlyList<StockAnalysisRow> Rows,
    int TotalInbound,
    int TotalReturn,
    int TotalSale,
    int TotalScrap,
    int TotalCheck,
    int TotalNetChange,
    decimal TotalLossAmount);

/// <summary>周转预警行（1:1 复刻 GmsTurnoverServiceImpl）。</summary>
public sealed record TurnoverWarningRow(
    long GoodsId,
    string GoodsName,
    decimal CurrentStock,
    int Sales30Days,
    int Sales90Days,
    DateTime? LastSaleTime,
    int DeadDays,
    string WarningType,
    decimal SuggestedQty);

public sealed record TurnoverWarningView(
    IReadOnlyList<TurnoverWarningRow> Replenish,
    IReadOnlyList<TurnoverWarningRow> DeadStock,
    IReadOnlyList<TurnoverWarningRow> TopReplenish,
    IReadOnlyList<TurnoverWarningRow> TopDeadStock);

public sealed record WarningTrendView(
    IReadOnlyList<string> Dates,
    IReadOnlyList<int> ReplenishCounts,
    IReadOnlyList<int> DeadStockCounts,
    IReadOnlyList<string> TopReplenishFreq,
    IReadOnlyList<string> TopDeadStockFreq);
