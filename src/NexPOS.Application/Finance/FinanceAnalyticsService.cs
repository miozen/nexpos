using NexPOS.Application.Abstractions;
using NexPOS.Application.Finance.Analytics;
using NexPOS.Application.System;

namespace NexPOS.Application.Finance;

/// <summary>
/// R3.8 财务、交接班与决策看板统一核算门面（Facade）：
/// 对外保持完整签名与 DI 兼容性，内部委托至仪表盘、交接班、销售决策分析与利润资金报表四个高内聚子服务。
/// </summary>
public sealed class FinanceAnalyticsService
{
    private readonly DashboardFinanceService _dashboard;
    private readonly ShiftHandoverService _shiftHandover;
    private readonly SalesDecisionAnalyticsService _salesDecision;
    private readonly ProfitAndFundFlowService _profitAndFundFlow;

    public FinanceAnalyticsService(
        IPersistenceSessionFactory sessionFactory,
        CurrentUserSession? currentUser = null,
        WanxiangStorageOptions? storage = null)
    {
        _dashboard = new DashboardFinanceService(sessionFactory, currentUser);
        _shiftHandover = new ShiftHandoverService(sessionFactory, currentUser, storage);
        _salesDecision = new SalesDecisionAnalyticsService(sessionFactory, currentUser);
        _profitAndFundFlow = new ProfitAndFundFlowService(sessionFactory, currentUser);
    }

    // ==================== 1. 首页仪表盘与今日财务大屏 ====================

    public Task<DashboardSummaryDto> GetDashboardSummaryAsync(string timeRange = "today", CancellationToken ct = default)
        => _dashboard.GetDashboardSummaryAsync(timeRange, ct);

    public Task<FinanceTodayDto> GetFinanceTodayAsync(DateTime dateLocal, CancellationToken ct = default)
        => _dashboard.GetFinanceTodayAsync(dateLocal, ct);

    // ==================== 2. 交接班对账单 ====================

    public Task<(DateTime StartLocal, DateTime EndLocal, DateTime? LastHandoverLocal, string? LastOperator)> GetShiftHandoverDefaultsAsync(CancellationToken ct = default)
        => _shiftHandover.GetShiftHandoverDefaultsAsync(ct);

    public Task ConfirmShiftHandoverAsync(DateTime handoverEndLocal, CancellationToken ct = default)
        => _shiftHandover.ConfirmShiftHandoverAsync(handoverEndLocal, ct);

    public Task<ShiftHandoverDto> GetShiftHandoverAsync(
        DateTime shiftStartLocal,
        DateTime? shiftEndLocal = null,
        string? cashierName = null,
        CancellationToken ct = default)
        => _shiftHandover.GetShiftHandoverAsync(shiftStartLocal, shiftEndLocal, cashierName, ct);

    // ==================== 3. 利润审计与核心财务报表 ====================

    public Task<List<ProfitRankingItemDto>> GetProfitRankingAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _profitAndFundFlow.GetProfitRankingAsync(startDateLocal, endDateLocal, ct);

    public Task<GrossMarginAuditPageDto> GetGrossMarginAuditAsync(string? keyword, bool anomalyOnly, int page = 1, int pageSize = 50, CancellationToken ct = default)
        => _profitAndFundFlow.GetGrossMarginAuditAsync(keyword, anomalyOnly, page, pageSize, ct);

    public Task<FinanceOverviewDto> GetFinanceOverviewAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _profitAndFundFlow.GetFinanceOverviewAsync(startDateLocal, endDateLocal, ct);

    public Task<FundFlowAnalysisDto> GetFundFlowAnalysisAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        string? bizTypeFilter = null,
        string? channelFilter = null,
        CancellationToken ct = default)
        => _profitAndFundFlow.GetFundFlowAnalysisAsync(startDateLocal, endDateLocal, bizTypeFilter, channelFilter, ct);

    public Task<ProductProfitReportDto> GetProductProfitReportAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        string? keyword = null,
        long? categoryId = null,
        long? brandId = null,
        string? profitFilter = null,
        string? sortBy = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
        => _profitAndFundFlow.GetProductProfitReportAsync(startDateLocal, endDateLocal, keyword, categoryId, brandId, profitFilter, sortBy, page, pageSize, ct);

    public Task<OperatingProfitReportDto> GetOperatingProfitReportAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _profitAndFundFlow.GetOperatingProfitReportAsync(startDateLocal, endDateLocal, ct);

    // ==================== 4. 销售与经营决策分析 ====================

    public Task<PayChannelAnalysisDto> GetPayChannelAnalysisAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _salesDecision.GetPayChannelAnalysisAsync(startDateLocal, endDateLocal, ct);

    public Task<RiskRadarDto> GetRiskRadarAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _salesDecision.GetRiskRadarAsync(startDateLocal, endDateLocal, ct);

    public Task<SalesOverviewDto> GetSalesOverviewAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _salesDecision.GetSalesOverviewAsync(startDateLocal, endDateLocal, ct);

    public Task<PerformanceReportDto> GetPerformanceReportAsync(DateTime startDateLocal, DateTime endDateLocal, string dimension = "DAILY", CancellationToken ct = default)
        => _salesDecision.GetPerformanceReportAsync(startDateLocal, endDateLocal, dimension, ct);

    public Task<List<SalesOrderDrillRowDto>> ListOrdersInPeriodAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
        => _salesDecision.ListOrdersInPeriodAsync(startDateLocal, endDateLocal, ct);

    public Task<List<TrafficBucketDto>> GetTrafficAnalysisAsync(int? dayOfWeekIso = null, CancellationToken ct = default)
        => _salesDecision.GetTrafficAnalysisAsync(dayOfWeekIso, ct);

    public Task<TideAnalysisDto> GetTideAnalysisAsync(CancellationToken ct = default)
        => _salesDecision.GetTideAnalysisAsync(ct);
}
