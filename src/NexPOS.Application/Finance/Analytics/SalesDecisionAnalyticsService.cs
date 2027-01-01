using System.Globalization;
using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Finance;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using static NexPOS.Application.Finance.Analytics.FinanceAnalyticsShared;

namespace NexPOS.Application.Finance.Analytics;

/// <summary>支付渠道、收银风控、销售大盘、销售利润报表、客流时段与潮汐趋势子服务。</summary>
internal sealed class SalesDecisionAnalyticsService(
    IPersistenceSessionFactory sessionFactory,
    CurrentUserSession? currentUser)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly CurrentUserSession? _currentUser = currentUser;

    // ==================== 6. 支付渠道占比分析 ====================

    public async Task<PayChannelAnalysisDto> GetPayChannelAnalysisAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);

        var effectiveOrders = orders
            .Where(o => IsEffective(o.Status))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var effectiveNos = effectiveOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var rangePays = pays.Where(p => effectiveNos.Contains(p.OrderNo)).ToList();

        var promoDiscount = PosMath.RoundHalfUp(effectiveOrders.Sum(o => o.ActualCouponDeduct + o.WaivedCouponAmount + o.UseVoucherAmount + o.ManualDiscountAmount));
        var channels = BuildPayChannelBreakdown(rangePays, 0m);
        if (promoDiscount > 0m)
        {
            var baseTotal = channels.Sum(c => c.Amount) + promoDiscount;
            channels = channels
                .Append(new PayChannelItemDto("PROMO", "营销优惠与券抵扣", promoDiscount, 0m, effectiveOrders.Count(o => o.ActualCouponDeduct + o.UseVoucherAmount + o.ManualDiscountAmount > 0m)))
                .Select(c => c with { SharePercent = baseTotal > 0m ? PosMath.RoundHalfUp(c.Amount / baseTotal * 100m, 1) : 0m })
                .OrderByDescending(c => c.Amount)
                .ToList();
        }

        var total = PosMath.RoundHalfUp(channels.Sum(c => c.Amount));
        var daily = BuildDailyPoints(startDay, endDay, orders, pays, recharges);
        return new PayChannelAnalysisDto(startDay, endDay, total, channels, daily);
    }

    // ==================== 7. 收银风控雷达 ====================

    public async Task<RiskRadarDto> GetRiskRadarAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = (await db.ListSalesOrdersAsync(ct))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();

        var abnormal = new List<AbnormalOrderRiskDto>();
        foreach (var o in orders)
        {
            var profit = PosMath.RoundHalfUp(o.FinalSalesAmount - o.CostAmount);
            var isRefund = o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn;
            var isLoss = IsEffective(o.Status) && profit < 0m;
            var isManual = o.ManualDiscountAmount > 0m;

            if (isLoss || isManual || isRefund)
            {
                var tags = new List<string>();
                if (isLoss) tags.Add("负毛利倒挂");
                if (isManual) tags.Add("手工改价");
                if (isRefund) tags.Add(o.Status == SalesOrder.StatusPartialRefunded ? "部分退款" : "整单退款");
                abnormal.Add(new AbnormalOrderRiskDto(
                    o.PaymentTime, o.OrderNo, string.IsNullOrWhiteSpace(o.CreateBy) ? "未知" : o.CreateBy!,
                    string.Join(" / ", tags), o.FinalSalesAmount, o.ManualDiscountAmount, o.CostAmount, profit));
            }
        }

        var totalLoss = PosMath.RoundHalfUp(abnormal.Where(a => a.GrossProfit < 0m).Sum(a => Math.Abs(a.GrossProfit)));
        var totalManual = PosMath.RoundHalfUp(orders.Sum(o => o.ManualDiscountAmount));
        var totalRefundCount = orders.Count(o => o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn);

        var cashierRisks = orders
            .GroupBy(o => string.IsNullOrWhiteSpace(o.CreateBy) ? "未知" : o.CreateBy!)
            .Select(g => new CashierRiskItemDto(
                g.Key, g.Count(),
                g.Count(o => o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn),
                PosMath.RoundHalfUp(g.Sum(o => o.ManualDiscountAmount)),
                PosMath.RoundHalfUp(g.Where(o => IsEffective(o.Status) && o.FinalSalesAmount < o.CostAmount).Sum(o => o.CostAmount - o.FinalSalesAmount))))
            .OrderByDescending(x => x.ManualDiscountAmount)
            .ThenByDescending(x => x.RefundCount)
            .ToList();

        return new RiskRadarDto(startDay, endDay, abnormal.Count, totalLoss, totalManual, totalRefundCount, cashierRisks, abnormal.OrderByDescending(x => x.PaymentTime).ToList());
    }

    // ==================== 8. 销售大盘（1:1 含出库总件数 + 会员 vs 散客双图） ====================

    public async Task<SalesOverviewDto> GetSalesOverviewAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);

        var effective = orders
            .Where(o => IsEffective(o.Status))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var effectiveNos = effective.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);

        var netSales = PosMath.RoundHalfUp(effective.Sum(o => o.FinalSalesAmount));
        var cost = PosMath.RoundHalfUp(effective.Sum(o => o.CostAmount));
        var profit = PosMath.RoundHalfUp(netSales - cost);
        var avgTicket = effective.Count > 0 ? PosMath.RoundHalfUp(netSales / effective.Count) : 0m;
        var margin = netSales > 0m ? PosMath.RoundHalfUp(profit / netSales * 100m, 1) : 0m;
        var totalGoodsCount = PosMath.RoundHalfUp(items.Where(i => effectiveNos.Contains(i.OrderNo)).Sum(i => Math.Max(0m, i.Quantity - i.ReturnQuantity)), PosMath.QuantityScale);

        var series = BuildDailyPoints(startDay, endDay, orders, pays, recharges);

        // 会员 vs 散客 经营质量拆解（按日）
        var byDay = effective.GroupBy(o => o.PaymentTime.ToLocalTime().Date).ToDictionary(g => g.Key, g => g.ToList());
        var mvg = new List<MemberVsGuestPointDto>();
        for (var d = startDay; d <= endDay; d = d.AddDays(1))
        {
            byDay.TryGetValue(d, out var dayOrds);
            dayOrds ??= [];
            var mOrds = dayOrds.Where(o => o.MemberId > 0).ToList();
            var gOrds = dayOrds.Where(o => o.MemberId <= 0).ToList();
            var mSales = PosMath.RoundHalfUp(mOrds.Sum(o => o.FinalSalesAmount));
            var gSales = PosMath.RoundHalfUp(gOrds.Sum(o => o.FinalSalesAmount));
            var mAsp = mOrds.Count > 0 ? PosMath.RoundHalfUp(mSales / mOrds.Count) : 0m;
            var gAsp = gOrds.Count > 0 ? PosMath.RoundHalfUp(gSales / gOrds.Count) : 0m;
            mvg.Add(new MemberVsGuestPointDto(d.ToString("MM-dd"), mSales, gSales, mAsp, gAsp));
        }

        return new SalesOverviewDto(startDay, endDay, netSales, profit, effective.Count, avgTicket, totalGoodsCount, margin, series, mvg);
    }

    // ==================== 9. 销售利润报表（日/周/月/年，自决策看板迁入并增强） ====================

    public async Task<PerformanceReportDto> GetPerformanceReportAsync(DateTime startDateLocal, DateTime endDateLocal, string dimension = "DAILY", CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;
        var dim = (dimension ?? "DAILY").Trim().ToUpperInvariant();

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var allOrders = (await db.ListSalesOrdersAsync(ct))
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var items = await db.ListSalesOrderItemsAsync(ct);

        var effectiveNos = allOrders.Where(o => IsEffective(o.Status)).Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var missingCostCount = items.Count(i => effectiveNos.Contains(i.OrderNo) && (i.Quantity - i.ReturnQuantity) > 0m && i.PurchasePrice <= 0m);

        var rows = allOrders
            .GroupBy(o => FormatPeriodKey(o.PaymentTime.ToLocalTime().Date, dim))
            .OrderByDescending(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var eff = g.Where(o => IsEffective(o.Status)).ToList();
                var recv = PosMath.RoundHalfUp(g.Sum(o => o.TotalAmount));
                var net = PosMath.RoundHalfUp(eff.Sum(o => o.FinalSalesAmount));
                var cost = PosMath.RoundHalfUp(eff.Sum(o => o.CostAmount));
                var profit = PosMath.RoundHalfUp(net - cost);
                var margin = net > 0m ? PosMath.RoundHalfUp(profit / net * 100m, 2) : 0m;
                var coupon = PosMath.RoundHalfUp(eff.Sum(o => o.ActualCouponDeduct));
                var waived = PosMath.RoundHalfUp(eff.Sum(o => o.WaivedCouponAmount));
                var voucher = PosMath.RoundHalfUp(eff.Sum(o => o.UseVoucherAmount));
                var manual = PosMath.RoundHalfUp(eff.Sum(o => o.ManualDiscountAmount));
                var payAmt = PosMath.RoundHalfUp(g.Sum(o => o.PayAmount));
                var refund = PosMath.RoundHalfUp(Math.Max(0m, payAmt - net));
                var minDate = g.Min(o => o.PaymentTime.ToLocalTime().Date);
                var maxDate = g.Max(o => o.PaymentTime.ToLocalTime().Date);
                return new PerformanceReportRowDto(
                    g.Key, eff.Count, recv, net, cost, profit, margin,
                    coupon, waived, voucher, manual, refund, minDate, maxDate);
            })
            .ToList();

        var totOrders = rows.Sum(r => r.OrderCount);
        var totRecv = PosMath.RoundHalfUp(rows.Sum(r => r.ReceivableAmount));
        var totNet = PosMath.RoundHalfUp(rows.Sum(r => r.NetSalesAmount));
        var totCost = PosMath.RoundHalfUp(rows.Sum(r => r.CostAmount));
        var totProfit = PosMath.RoundHalfUp(totNet - totCost);
        var overallMargin = totNet > 0m ? PosMath.RoundHalfUp(totProfit / totNet * 100m, 2) : 0m;
        var totCoupon = PosMath.RoundHalfUp(rows.Sum(r => r.ActualCouponDeduct));
        var totWaived = PosMath.RoundHalfUp(rows.Sum(r => r.WaivedCouponAmount));
        var totVoucher = PosMath.RoundHalfUp(rows.Sum(r => r.VoucherAmount));
        var totManual = PosMath.RoundHalfUp(rows.Sum(r => r.ManualDiscountAmount));
        var totRefund = PosMath.RoundHalfUp(rows.Sum(r => r.RefundAmount));

        return new PerformanceReportDto(
            dim, startDay, endDay, rows, totOrders, totRecv, totNet, totCost, totProfit, overallMargin,
            totCoupon, totWaived, totVoucher, totManual, totRefund, missingCostCount);
    }

    public async Task<List<SalesOrderDrillRowDto>> ListOrdersInPeriodAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        return orders
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .OrderByDescending(o => o.PaymentTime)
            .Select(o => new SalesOrderDrillRowDto(
                o.PaymentTime,
                o.OrderNo,
                string.IsNullOrWhiteSpace(o.MemberName) ? "散客" : o.MemberName,
                o.Status,
                string.IsNullOrWhiteSpace(o.CreateBy) ? "—" : o.CreateBy!,
                o.TotalAmount,
                o.FinalSalesAmount,
                o.CostAmount,
                IsEffective(o.Status) ? PosMath.RoundHalfUp(o.FinalSalesAmount - o.CostAmount) : 0m))
            .ToList();
    }

    // ==================== 10. 客流时段分析（1:1 28天采样日均 + 建议空闲窗口） ====================

    public async Task<List<TrafficBucketDto>> GetTrafficAnalysisAsync(int? dayOfWeekIso = null, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var windowStart = DateTime.Today.AddDays(-27);
        var filterDow = dayOfWeekIso.HasValue && dayOfWeekIso.Value is >= 1 and <= 7 ? dayOfWeekIso.Value : (int?)null;
        var sampleDays = filterDow.HasValue ? 4m : 28m;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var strategy = await db.GetBusinessStrategyAsync(ct);
        var orderThreshold = strategy?.TrafficOrderThreshold ?? 1.0m;
        var valueThreshold = strategy?.TrafficValueThreshold ?? 50.0m;

        var effective = (await db.ListSalesOrdersAsync(ct))
            .Where(o => IsEffective(o.Status))
            .Where(o => o.PaymentTime.ToLocalTime().Date >= windowStart)
            .Where(o => !filterDow.HasValue || ToIsoDayOfWeek(o.PaymentTime.ToLocalTime().DayOfWeek) == filterDow.Value)
            .ToList();

        var grouped = effective
            .GroupBy(o => o.PaymentTime.ToLocalTime().Hour)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: PosMath.RoundHalfUp(g.Sum(x => x.FinalSalesAmount))));

        var result = new List<TrafficBucketDto>(24);
        for (var h = 0; h < 24; h++)
        {
            grouped.TryGetValue(h, out var v);
            var avgCount = PosMath.RoundHalfUp(v.Count / sampleDays, 2);
            var avgAmount = PosMath.RoundHalfUp(v.Amount / sampleDays, 2);
            var avgTicket = v.Count > 0 ? PosMath.RoundHalfUp(v.Amount / v.Count) : 0m;
            // 1:1 旧版安全空闲窗口口径：营业时间 09-21 点中，平均产出 < 策略阈值且平均单量 < 策略阈值
            var suggestion = (h is >= 9 and <= 21 && avgAmount < valueThreshold && avgCount < orderThreshold) ? "OUT" : "STAY";
            result.Add(new TrafficBucketDto(h, $"{h:D2}:00", v.Count, v.Amount, avgCount, avgAmount, avgTicket, sampleDays, suggestion));
        }

        return result;
    }

    // ==================== 11. 潮汐趋势分析（1:1 日均单量 + 日均产出 + 历史周期推算） ====================

    public async Task<TideAnalysisDto> GetTideAnalysisAsync(CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var strategy = await db.GetBusinessStrategyAsync(ct);
        var weeklyDays = strategy?.WeeklyAnalysisDays ?? 180;
        var monthlyDays = strategy?.MonthlyAnalysisDays ?? 365;
        var today = DateTime.Today;
        var weeklyCutoff = today.AddDays(-(weeklyDays - 1));
        var monthlyCutoff = today.AddDays(-(monthlyDays - 1));

        var allEffective = (await db.ListSalesOrdersAsync(ct))
            .Where(o => IsEffective(o.Status))
            .ToList();

        var weeklyEffective = allEffective.Where(o => o.PaymentTime.ToLocalTime().Date >= weeklyCutoff).ToList();
        var monthlyEffective = allEffective.Where(o => o.PaymentTime.ToLocalTime().Date >= monthlyCutoff).ToList();

        var weekSpan = weeklyEffective.Count > 0
            ? Math.Max(1m, (decimal)(weeklyEffective.Max(o => o.PaymentTime.ToLocalTime().Date) - weeklyEffective.Min(o => o.PaymentTime.ToLocalTime().Date)).TotalDays + 1m)
            : 1m;
        var monthSpan = monthlyEffective.Count > 0
            ? Math.Max(1m, (decimal)(monthlyEffective.Max(o => o.PaymentTime.ToLocalTime().Date) - monthlyEffective.Min(o => o.PaymentTime.ToLocalTime().Date)).TotalDays + 1m)
            : 1m;

        var weekCycles = Math.Max(1m, PosMath.RoundHalfUp(weekSpan / 7m, 1));
        var monthCycles = Math.Max(1m, PosMath.RoundHalfUp(monthSpan / 30m, 1));

        var weekNames = new[] { "", "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
        var byWeek = weeklyEffective
            .GroupBy(o => ToIsoDayOfWeek(o.PaymentTime.ToLocalTime().DayOfWeek))
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: PosMath.RoundHalfUp(g.Sum(x => x.FinalSalesAmount))));

        var weekly = Enumerable.Range(1, 7).Select(d =>
        {
            byWeek.TryGetValue(d, out var v);
            var avgCount = PosMath.RoundHalfUp(v.Count / weekCycles, 2);
            var avgAmt = PosMath.RoundHalfUp(v.Amount / weekCycles, 2);
            var avgTicket = v.Count > 0 ? PosMath.RoundHalfUp(v.Amount / v.Count) : 0m;
            return new TrafficBucketDto(d, weekNames[d], v.Count, v.Amount, avgCount, avgAmt, avgTicket, weekCycles, "STAY");
        }).ToList();

        var byDayOfMonth = monthlyEffective
            .GroupBy(o => o.PaymentTime.ToLocalTime().Day)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: PosMath.RoundHalfUp(g.Sum(x => x.FinalSalesAmount))));

        var monthly = Enumerable.Range(1, 31).Select(d =>
        {
            byDayOfMonth.TryGetValue(d, out var v);
            var avgCount = PosMath.RoundHalfUp(v.Count / monthCycles, 2);
            var avgAmt = PosMath.RoundHalfUp(v.Amount / monthCycles, 2);
            var avgTicket = v.Count > 0 ? PosMath.RoundHalfUp(v.Amount / v.Count) : 0m;
            return new TrafficBucketDto(d, $"{d}日", v.Count, v.Amount, avgCount, avgAmt, avgTicket, monthCycles, "STAY");
        }).ToList();

        return new TideAnalysisDto(weekCycles, monthCycles, weekly, monthly);
    }

}