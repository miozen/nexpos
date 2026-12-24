namespace NexPOS.Application.Finance;

public sealed record DashboardRecentOrderDto(
    string OrderNo,
    string MemberName,
    decimal FinalSalesAmount,
    string StatusText,
    DateTime PaymentTime);

public sealed record DailyFinancePointDto(
    string DateLabel,
    decimal NetSales,
    decimal GrossProfit,
    decimal RechargeIncome,
    decimal RefundAmount,
    int OrderCount);

public sealed record DashboardSummaryDto(
    decimal TodayNetSales,
    decimal TodayGrossProfit,
    int TodayOrderCount,
    decimal TodayRechargeIncome,
    decimal TotalMemberBalanceLiability,
    int TotalActiveMembers,
    IReadOnlyList<DailyFinancePointDto> Last7Days,
    IReadOnlyList<DashboardRecentOrderDto> RecentOrders);

public sealed record PayChannelItemDto(
    string ChannelCode,
    string ChannelName,
    decimal Amount,
    decimal SharePercent,
    int Count);

public sealed record FinanceTodayDto(
    DateTime Date,
    decimal TotalAmount,
    decimal ActualCouponDeduct,
    decimal WaivedCouponAmount,
    decimal VoucherAmount,
    decimal ManualDiscountAmount,
    decimal PayAmount,
    decimal RefundAmount,
    decimal NetIncome,
    decimal GrossProfit,
    decimal ExternalIncome,
    decimal TotalDebt,
    IReadOnlyList<PayChannelItemDto> PayBreakdown,
    IReadOnlyList<DailyFinancePointDto> Last7Days);

public sealed record ShiftHandoverDto(
    string CashierName,
    DateTime ShiftStartTime,
    DateTime ShiftEndTime,
    int OrderCount,
    decimal CashPay,
    decimal ScanPay,
    IReadOnlyList<PayChannelItemDto> ScanPayBreakdown,
    decimal BalancePay,
    decimal GrossReceived,
    decimal RefundAmount,
    decimal NetIncome,
    decimal MemberCouponPay,
    int VoucherCount,
    decimal VoucherDiscount,
    decimal WaivedCouponAmount,
    decimal ManualDiscount);

public sealed record ProfitRankingItemDto(
    int Rank,
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    decimal TotalQuantity,
    decimal TotalSales,
    decimal TotalCost,
    decimal TotalProfit,
    decimal ProfitMarginPercent);

public sealed record GrossMarginAuditItemDto(
    DateTime CreateTime,
    string OrderNo,
    long GoodsId,
    string GoodsName,
    decimal SalePrice,
    decimal ActualPrice,
    decimal PurchasePrice,
    decimal Quantity,
    decimal UnitProfit,
    decimal ProfitMarginPercent,
    bool IsMissingCost,
    bool IsNegativeProfit)
{
    public bool IsAnomaly => IsMissingCost || IsNegativeProfit;
}

public sealed record GrossMarginAuditPageDto(
    int Total,
    int AnomalyCount,
    IReadOnlyList<GrossMarginAuditItemDto> Items);

public sealed record PayChannelAnalysisDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal TotalAmount,
    IReadOnlyList<PayChannelItemDto> Channels,
    IReadOnlyList<DailyFinancePointDto> DailyTrend);

public sealed record CashierRiskItemDto(
    string CashierName,
    int OrderCount,
    int RefundCount,
    decimal ManualDiscountAmount,
    decimal LossAmount);

public sealed record AbnormalOrderRiskDto(
    DateTime PaymentTime,
    string OrderNo,
    string CashierName,
    string RiskTag,
    decimal FinalSalesAmount,
    decimal ManualDiscountAmount,
    decimal CostAmount,
    decimal GrossProfit);

public sealed record RiskRadarDto(
    DateTime StartDate,
    DateTime EndDate,
    int AbnormalOrderCount,
    decimal TotalLossAmount,
    decimal TotalManualDiscount,
    int TotalRefundCount,
    IReadOnlyList<CashierRiskItemDto> CashierRisks,
    IReadOnlyList<AbnormalOrderRiskDto> AbnormalOrders);

public sealed record SalesOverviewDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal NetSales,
    decimal GrossProfit,
    int OrderCount,
    decimal AvgTicket,
    decimal ProfitMarginPercent,
    IReadOnlyList<DailyFinancePointDto> DailySeries);

public sealed record PerformanceReportRowDto(
    string Period,
    int OrderCount,
    decimal ReceivableAmount,
    decimal NetSalesAmount,
    decimal CostAmount,
    decimal GrossProfit,
    decimal ProfitMarginPercent);

public sealed record PerformanceReportDto(
    string Dimension,
    DateTime StartDate,
    DateTime EndDate,
    IReadOnlyList<PerformanceReportRowDto> Rows,
    int TotalOrders,
    decimal TotalReceivable,
    decimal TotalNetSales,
    decimal TotalCost,
    decimal TotalGrossProfit,
    decimal OverallMarginPercent);

public sealed record TrafficBucketDto(
    int Key,
    string Label,
    int OrderCount,
    decimal SalesAmount,
    decimal AvgTicket);

public sealed record TideAnalysisDto(
    IReadOnlyList<TrafficBucketDto> WeeklyBuckets,
    IReadOnlyList<TrafficBucketDto> MonthlyBuckets);
