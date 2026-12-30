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
    decimal ManualDiscount,
    decimal RechargeCashAmount = 0m,
    decimal RechargeScanAmount = 0m,
    decimal RechargeTotalAmount = 0m,
    decimal CashRefundAmount = 0m,
    decimal ExpectedCashDrawerAmount = 0m);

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
    decimal ProfitMarginPercent,
    decimal ActualCouponDeduct = 0m,
    decimal WaivedCouponAmount = 0m,
    decimal VoucherAmount = 0m,
    decimal ManualDiscountAmount = 0m,
    decimal RefundAmount = 0m,
    DateTime PeriodStartDate = default,
    DateTime PeriodEndDate = default);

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
    decimal OverallMarginPercent,
    decimal TotalActualCouponDeduct = 0m,
    decimal TotalWaivedCouponAmount = 0m,
    decimal TotalVoucherAmount = 0m,
    decimal TotalManualDiscountAmount = 0m,
    decimal TotalRefundAmount = 0m,
    int MissingCostItemCount = 0);

// ==================== FM-03 ~ FM-07 新增财务核算 DTO ====================

public sealed record FinanceOverviewDto(
    DateTime StartDate,
    DateTime EndDate,
    // 销售与利润
    decimal SalesNetRevenue,
    decimal SalesCost,
    decimal SalesGrossProfit,
    decimal SalesGrossMarginPercent,
    decimal OtherOperatingIncome,
    decimal OperatingExpense,
    decimal InventoryNetLoss,
    decimal OperatingProfit,
    bool HasOperatingExpenseRecorded,
    int MissingCostItemCount,
    // 资金与会员资产
    decimal ExternalInflow,
    decimal ExternalRefund,
    decimal ExternalNetInflow,
    decimal EndingMemberBalance,
    bool IsEndingBalanceHistorical,
    decimal RechargeAmount,
    decimal BalanceConsumeAmount,
    decimal EquityPackageAmount,
    // 销售收入核算等式
    decimal TotalAmount,
    decimal ActualCouponDeduct,
    decimal WaivedCouponAmount,
    decimal VoucherAmount,
    decimal ManualDiscountAmount,
    decimal PayAmount,
    decimal RefundAmount,
    // 趋势与渠道
    IReadOnlyList<DailyFinancePointDto> TrendSeries,
    IReadOnlyList<PayChannelItemDto> PayBreakdown);

public sealed record ExternalFundFlowRowDto(
    string SourceCode,
    string SourceName,
    string BizType,
    decimal InflowAmount,
    decimal OutflowAmount,
    decimal NetAmount,
    int Count);

public sealed record FundFlowAnalysisDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal TotalInflow,
    decimal TotalOutflow,
    decimal NetInflow,
    IReadOnlyList<ExternalFundFlowRowDto> ExternalFlows,
    decimal SalesPaymentTotal,
    IReadOnlyList<PayChannelItemDto> SalesPaymentChannels,
    decimal MemberCouponDeduct,
    decimal WaivedCouponAmount,
    decimal VoucherDeduct,
    decimal ManualDiscount,
    IReadOnlyList<DailyFinancePointDto> DailyTrend);

public sealed record ProductProfitItemDto(
    int Rank,
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    long? CategoryId,
    string CategoryName,
    long? BrandId,
    string BrandName,
    decimal NetQuantity,
    decimal NetSales,
    decimal Cost,
    decimal Profit,
    decimal MarginPercent,
    decimal ContributionPercent,
    bool HasMissingCost);

public sealed record ProductProfitGroupSummaryDto(
    long? GroupId,
    string GroupName,
    int SkuCount,
    decimal NetQuantity,
    decimal NetSales,
    decimal Cost,
    decimal Profit,
    decimal MarginPercent,
    decimal ContributionPercent);

public sealed record ProductProfitReportDto(
    DateTime StartDate,
    DateTime EndDate,
    int TotalSkuCount,
    int FilteredSkuCount,
    int MissingCostSkuCount,
    int NegativeProfitSkuCount,
    decimal TotalNetSales,
    decimal TotalCost,
    decimal TotalProfit,
    decimal OverallMarginPercent,
    IReadOnlyList<ProductProfitItemDto> PagedItems,
    IReadOnlyList<ProductProfitGroupSummaryDto> CategorySummaries,
    IReadOnlyList<ProductProfitGroupSummaryDto> BrandSummaries,
    IReadOnlyList<ProductProfitItemDto> Top50Ranking);

public sealed record OperatingProfitCategoryRowDto(
    long CategoryId,
    string CategoryName,
    decimal CurrentAmount,
    decimal PreviousAmount,
    decimal SharePercent);

public sealed record OperatingProfitReportDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime PrevStartDate,
    DateTime PrevEndDate,
    // 本期
    decimal SalesNetRevenue,
    decimal SalesCost,
    decimal SalesGrossProfit,
    decimal OtherOperatingIncome,
    decimal OperatingExpense,
    decimal InventoryNetLoss,
    decimal OperatingProfit,
    decimal OperatingProfitMarginPercent,
    // 上期
    decimal PrevSalesNetRevenue,
    decimal PrevSalesCost,
    decimal PrevSalesGrossProfit,
    decimal PrevOtherOperatingIncome,
    decimal PrevOperatingExpense,
    decimal PrevInventoryNetLoss,
    decimal PrevOperatingProfit,
    // 环比与明细
    decimal? OperatingProfitMoMPercent,
    IReadOnlyList<OperatingProfitCategoryRowDto> IncomeCategories,
    IReadOnlyList<OperatingProfitCategoryRowDto> ExpenseCategories,
    bool HasOperatingExpenseRecorded,
    int MissingCostItemCount);

public sealed record SalesOrderDrillRowDto(
    DateTime PaymentTime,
    string OrderNo,
    string MemberName,
    string Status,
    string OperatorName,
    decimal TotalAmount,
    decimal FinalSalesAmount,
    decimal CostAmount,
    decimal GrossProfit);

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
