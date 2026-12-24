namespace NexPOS.Application.Finance;

public sealed record DailyFinancePointDto(
    string DateLabel,
    decimal NetSales,
    decimal GrossProfit,
    decimal RechargeIncome,
    decimal RefundAmount,
    int OrderCount,
    decimal ScanPay = 0m,
    decimal CashPay = 0m,
    decimal TotalInflow = 0m);

public sealed record DashboardPeriodKpiDto(
    decimal SaleCount,
    decimal Profit,
    decimal AvgOrderValue,
    int OrderCount,
    decimal? SalesTrendPercent,
    decimal? ProfitTrendPercent,
    decimal? AspTrendPercent,
    decimal? OrdersTrendPercent);

public sealed record DashboardAlertDto(
    string Level, // info / success / warning / error
    string Title,
    string Description);

public sealed record BrandSalesSliceDto(
    string BrandName,
    decimal SalesAmount,
    decimal SharePercent);

public sealed record BrandMemberLevelCountDto(
    string BrandName,
    string LevelCode,
    string LevelDisplayName,
    int MemberCount);

public sealed record DashboardSummaryDto(
    string TimeRange,
    DashboardPeriodKpiDto Today,
    DashboardPeriodKpiDto Month,
    DashboardPeriodKpiDto Year,
    DashboardPeriodKpiDto Total,
    decimal InventoryValue,
    int TotalActiveMembers,
    IReadOnlyList<DashboardAlertDto> Alerts,
    IReadOnlyList<DailyFinancePointDto> TrendSeries,
    IReadOnlyList<BrandSalesSliceDto> BrandSales,
    IReadOnlyList<BrandMemberLevelCountDto> MemberLevelMatrix);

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

public sealed record MemberVsGuestPointDto(
    string DateLabel,
    decimal MemberSales,
    decimal GuestSales,
    decimal MemberAsp,
    decimal GuestAsp);

public sealed record SalesOverviewDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal NetSales,
    decimal GrossProfit,
    int OrderCount,
    decimal AvgTicket,
    decimal TotalGoodsCount,
    decimal ProfitMarginPercent,
    IReadOnlyList<DailyFinancePointDto> DailySeries,
    IReadOnlyList<MemberVsGuestPointDto> MemberVsGuestSeries);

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
    int TotalOrderCount,
    decimal TotalSalesAmount,
    decimal AvgOrderCount,
    decimal AvgSalesAmount,
    decimal AvgTicket,
    decimal SampleDays,
    string Suggestion); // OUT / STAY

public sealed record TideAnalysisDto(
    decimal WeeklySampleCycles,
    decimal MonthlySampleCycles,
    IReadOnlyList<TrafficBucketDto> WeeklyBuckets,
    IReadOnlyList<TrafficBucketDto> MonthlyBuckets);
