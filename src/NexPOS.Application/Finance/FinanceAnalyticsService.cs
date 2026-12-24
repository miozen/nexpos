using System.Globalization;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Members;
using NexPOS.Domain.Pos;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.Finance;

/// <summary>
/// R3.8 财务、交接班与决策看板统一核算服务（1:1 复刻旧版 Money-POS 全口径财务公式）。
/// </summary>
public sealed class FinanceAnalyticsService
{
    private readonly IPersistenceSessionFactory _sessionFactory;

    public FinanceAnalyticsService(IPersistenceSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory;
    }

    // ==================== 1. 首页仪表盘（1:1 对齐 dashboard/index.vue） ====================

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(string timeRange = "today", CancellationToken ct = default)
    {
        var range = (timeRange ?? "today").Trim().ToLowerInvariant();
        if (range is not ("today" or "month" or "year" or "total")) range = "today";

        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var prevMonthStart = monthStart.AddMonths(-1);
        var prevMonthEnd = monthStart.AddDays(-1);
        var yearStart = new DateTime(today.Year, 1, 1);
        var prevYearStart = new DateTime(today.Year - 1, 1, 1);
        var prevYearEnd = new DateTime(today.Year - 1, 12, 31);

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);
        var members = await db.ListMembersAsync(ct);
        var memberBrandLevels = await db.ListMemberBrandLevelsAsync(ct);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var levels = (await db.ListMemberLevelsAsync(ct)).ToDictionary(x => x.LevelCode, x => x.DisplayName, StringComparer.OrdinalIgnoreCase);
        var products = await db.ListProductsAsync(ct);

        var activeMembers = members.Where(m => !m.Deleted).ToList();
        var activeMemberIds = activeMembers.Select(m => m.Id).ToHashSet();
        var inventoryValue = PosMath.RoundHalfUp(products.Where(p => !p.IsCombo && p.Stock > 0m).Sum(p => p.Stock * p.AvgCostPrice));

        var effectiveOrders = orders.Where(o => IsEffective(o.Status)).ToList();

        // 4 个周期 KPI + 环比涨跌幅
        var todayOrders = effectiveOrders.Where(o => o.PaymentTime.ToLocalTime().Date == today).ToList();
        var prev7Orders = effectiveOrders.Where(o =>
        {
            var d = o.PaymentTime.ToLocalTime().Date;
            return d >= today.AddDays(-7) && d < today;
        }).ToList();
        var todayKpi = BuildPeriodKpi(todayOrders, prev7Orders, divisor: 7m);

        var monthOrders = effectiveOrders.Where(o => o.PaymentTime.ToLocalTime().Date >= monthStart && o.PaymentTime.ToLocalTime().Date <= today).ToList();
        var prevMonthOrders = effectiveOrders.Where(o => o.PaymentTime.ToLocalTime().Date >= prevMonthStart && o.PaymentTime.ToLocalTime().Date <= prevMonthEnd).ToList();
        var monthKpi = BuildPeriodKpi(monthOrders, prevMonthOrders, divisor: 1m);

        var yearOrders = effectiveOrders.Where(o => o.PaymentTime.ToLocalTime().Date >= yearStart && o.PaymentTime.ToLocalTime().Date <= today).ToList();
        var prevYearOrders = effectiveOrders.Where(o => o.PaymentTime.ToLocalTime().Date >= prevYearStart && o.PaymentTime.ToLocalTime().Date <= prevYearEnd).ToList();
        var yearKpi = BuildPeriodKpi(yearOrders, prevYearOrders, divisor: 1m);

        var totalKpi = BuildPeriodKpi(effectiveOrders, null, divisor: 1m);

        // 智能经营诊断（基于今日 vs 过去 7 日均值）
        var alerts = new List<DashboardAlertDto>();
        var avg7Sales = prev7Orders.Count > 0 ? PosMath.RoundHalfUp(prev7Orders.Sum(o => o.FinalSalesAmount) / 7m) : 0m;
        if (avg7Sales > 0m && todayKpi.SaleCount < avg7Sales * 0.7m)
        {
            alerts.Add(new DashboardAlertDto("warning", "今日营收低于近7日均值", $"今日实收 ¥{todayKpi.SaleCount:N2}，低于近7日日均（¥{avg7Sales:N2}）超 30%，建议关注客流或开展满减活动。"));
        }
        else if (avg7Sales > 0m && todayKpi.SaleCount >= avg7Sales * 1.2m)
        {
            alerts.Add(new DashboardAlertDto("success", "今日营收表现亮眼", $"今日实收 ¥{todayKpi.SaleCount:N2}，超出近7日日均（¥{avg7Sales:N2}）20% 以上。"));
        }

        var lowStockCount = products.Count(p => !p.IsCombo && p.Stock <= 5m);
        if (lowStockCount > 0)
        {
            alerts.Add(new DashboardAlertDto("info", "低库存补货提醒", $"当前有 {lowStockCount} 款商品库存 ≤ 5 件，可在「周转预警中心」查看补货建议。"));
        }

        // 动态趋势序列
        List<DailyFinancePointDto> trendSeries = range switch
        {
            "month" => BuildDailyPoints(monthStart, today, orders, pays, recharges),
            "year" => BuildMonthlyPoints(today.Year, orders, recharges),
            "total" => BuildRecentMonthsPoints(today, 12, orders, recharges),
            _ => BuildDailyPoints(today.AddDays(-6), today, orders, pays, recharges)
        };

        // 品牌销售额（折前，按所选时间范围过滤）
        var rangeOrderNos = (range switch
        {
            "month" => monthOrders,
            "year" => yearOrders,
            "total" => effectiveOrders,
            _ => todayOrders
        }).Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);

        var prodMap = products.ToDictionary(p => p.Id);
        var brandSalesRaw = items
            .Where(i => rangeOrderNos.Contains(i.OrderNo))
            .Where(i => !prodMap.TryGetValue(i.GoodsId, out var p) || !p.IsCombo)
            .Select(i =>
            {
                var netQty = Math.Max(0m, i.Quantity - i.ReturnQuantity);
                var bId = i.BrandId ?? (prodMap.TryGetValue(i.GoodsId, out var p) ? p.BrandId : null);
                var bName = bId.HasValue && brands.TryGetValue(bId.Value, out var bn) ? bn : null;
                return (BrandName: bName, Amount: PosMath.RoundHalfUp(i.GoodsPrice * netQty));
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.BrandName) && x.Amount > 0m)
            .GroupBy(x => x.BrandName!)
            .Select(g => (Name: g.Key, Amount: PosMath.RoundHalfUp(g.Sum(x => x.Amount))))
            .OrderByDescending(x => x.Amount)
            .ToList();

        var totalBrandAmt = brandSalesRaw.Sum(x => x.Amount);
        var brandSales = brandSalesRaw
            .Select(x => new BrandSalesSliceDto(x.Name, x.Amount, totalBrandAmt > 0m ? PosMath.RoundHalfUp(x.Amount / totalBrandAmt * 100m, 1) : 0m))
            .ToList();

        // 品牌高等级会员分布矩阵（按品牌 × 会员等级统计人数，1:1 对齐旧版 memberBarChart）
        var matrix = memberBrandLevels
            .Where(x => activeMemberIds.Contains(x.MemberId))
            .Where(x => !string.Equals(x.LevelCode, "MEMBER", StringComparison.OrdinalIgnoreCase))
            .Select(x =>
            {
                var bName = long.TryParse(x.Brand, out var bid) && brands.TryGetValue(bid, out var bn) ? bn : x.Brand;
                var lName = levels.TryGetValue(x.LevelCode, out var ln) ? ln : x.LevelCode;
                return (BrandName: bName, x.LevelCode, LevelName: lName);
            })
            .GroupBy(x => new { x.BrandName, x.LevelCode, x.LevelName })
            .Select(g => new BrandMemberLevelCountDto(g.Key.BrandName, g.Key.LevelCode, g.Key.LevelName, g.Count()))
            .OrderBy(x => x.BrandName)
            .ThenByDescending(x => x.MemberCount)
            .ToList();

        return new DashboardSummaryDto(
            range, todayKpi, monthKpi, yearKpi, totalKpi,
            inventoryValue, activeMembers.Count, alerts, trendSeries, brandSales, matrix);
    }

    // ==================== 2. 今日财务大屏（资金瀑布等式 + 近 7 日 5 线趋势） ====================

    public async Task<FinanceTodayDto> GetFinanceTodayAsync(DateTime dateLocal, CancellationToken ct = default)
    {
        var day = dateLocal.Date;
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);
        var members = await db.ListMembersAsync(ct);

        var dayOrders = orders.Where(o => o.PaymentTime.ToLocalTime().Date == day && o.Status != SalesOrder.StatusClosed).ToList();
        var dayEffective = dayOrders.Where(o => IsEffective(o.Status)).ToList();
        var dayEffectiveNos = dayEffective.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);

        var totalAmount = PosMath.RoundHalfUp(dayOrders.Sum(o => o.TotalAmount));
        var actualCouponDeduct = PosMath.RoundHalfUp(dayEffective.Sum(o => o.ActualCouponDeduct));
        var waivedCoupon = PosMath.RoundHalfUp(dayEffective.Sum(o => o.WaivedCouponAmount));
        var voucherAmount = PosMath.RoundHalfUp(dayEffective.Sum(o => o.UseVoucherAmount));
        var manualDiscount = PosMath.RoundHalfUp(dayEffective.Sum(o => o.ManualDiscountAmount));
        var payAmount = PosMath.RoundHalfUp(dayOrders.Sum(o => o.PayAmount));
        var netIncome = PosMath.RoundHalfUp(dayEffective.Sum(o => o.FinalSalesAmount));
        var refundAmount = PosMath.RoundHalfUp(Math.Max(0m, payAmount - netIncome));
        var costAmount = PosMath.RoundHalfUp(dayEffective.Sum(o => o.CostAmount));
        var grossProfit = PosMath.RoundHalfUp(netIncome - costAmount);

        var dayPays = pays.Where(p => dayEffectiveNos.Contains(p.OrderNo)).ToList();
        var externalSales = dayPays.Where(p => !IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.PayAmount);
        var dayRechargeCash = recharges
            .Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m && r.CreateTime.ToLocalTime().Date == day)
            .Sum(r => r.RealAmount);
        var externalIncome = PosMath.RoundHalfUp(externalSales + dayRechargeCash);
        var totalDebt = PosMath.RoundHalfUp(members.Where(m => !m.Deleted).Sum(m => m.Balance));

        var breakdown = BuildPayChannelBreakdown(dayPays, dayRechargeCash);
        var last7 = BuildDailyPoints(day.AddDays(-6), day, orders, pays, recharges);

        return new FinanceTodayDto(
            day, totalAmount, actualCouponDeduct, waivedCoupon, voucherAmount, manualDiscount,
            payAmount, refundAmount, netIncome, grossProfit, externalIncome, totalDebt,
            breakdown, last7);
    }

    // ==================== 3. 交接班对账单 ====================

    public async Task<ShiftHandoverDto> GetShiftHandoverAsync(
        DateTime shiftStartLocal,
        DateTime? shiftEndLocal = null,
        string? cashierName = null,
        CancellationToken ct = default)
    {
        var endLocal = shiftEndLocal ?? DateTime.Now;
        var filterCashier = string.IsNullOrWhiteSpace(cashierName) ? null : cashierName.Trim();

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var coupons = await db.ListMemberCouponsAsync(ct);

        var shiftOrders = orders
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Where(o => { var t = o.PaymentTime.ToLocalTime(); return t >= shiftStartLocal && t <= endLocal; })
            .Where(o => filterCashier is null || (!string.IsNullOrWhiteSpace(o.CreateBy) && o.CreateBy.Contains(filterCashier, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var shiftOrderNos = shiftOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var shiftEffective = shiftOrders.Where(o => IsEffective(o.Status)).ToList();
        var shiftPays = pays.Where(p => shiftOrderNos.Contains(p.OrderNo)).ToList();

        var cashPay = PosMath.RoundHalfUp(shiftPays.Where(p => IsCode(p.PayMethodCode, "CASH")).Sum(p => p.PayAmount));
        var balancePay = PosMath.RoundHalfUp(shiftPays.Where(p => IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.PayAmount));
        var scanPays = shiftPays.Where(p => IsCode(p.PayMethodCode, "AGGREGATE")).ToList();
        var scanPay = PosMath.RoundHalfUp(scanPays.Sum(p => p.PayAmount));

        var scanBreakdown = scanPays
            .GroupBy(p => string.IsNullOrWhiteSpace(p.PayTag) ? "OTHER" : p.PayTag.Trim().ToUpperInvariant())
            .Select(g =>
            {
                var amt = PosMath.RoundHalfUp(g.Sum(x => x.PayAmount));
                var pct = scanPay > 0m ? PosMath.RoundHalfUp(amt / scanPay * 100m, 1) : 0m;
                return new PayChannelItemDto(g.Key, ResolvePayTagName(g.Key), amt, pct, g.Count());
            })
            .OrderByDescending(x => x.Amount)
            .ToList();

        var grossReceived = PosMath.RoundHalfUp(cashPay + scanPay + balancePay);
        var netIncome = PosMath.RoundHalfUp(shiftEffective.Sum(o => o.FinalSalesAmount));
        var refundAmount = PosMath.RoundHalfUp(Math.Max(0m, grossReceived - netIncome));

        var memberCouponPay = PosMath.RoundHalfUp(shiftEffective.Sum(o => o.ActualCouponDeduct));
        var voucherDiscount = PosMath.RoundHalfUp(shiftEffective.Sum(o => o.UseVoucherAmount));
        var voucherCount = coupons.Count(c => !string.IsNullOrWhiteSpace(c.OrderNo) && shiftOrderNos.Contains(c.OrderNo) && c.Status == "USED");
        var waivedCoupon = PosMath.RoundHalfUp(shiftEffective.Sum(o => o.WaivedCouponAmount));
        var manualDiscount = PosMath.RoundHalfUp(shiftEffective.Sum(o => o.ManualDiscountAmount));

        return new ShiftHandoverDto(
            filterCashier ?? "全部收银员",
            shiftStartLocal, endLocal, shiftOrders.Count,
            cashPay, scanPay, scanBreakdown, balancePay,
            grossReceived, refundAmount, netIncome,
            memberCouponPay, voucherCount, voucherDiscount, waivedCoupon, manualDiscount);
    }

    // ==================== 4. 商品毛利排行 ====================

    public async Task<List<ProfitRankingItemDto>> GetProfitRankingAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);

        var validNos = orders
            .Where(o => IsEffective(o.Status))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .Select(o => o.OrderNo)
            .ToHashSet(StringComparer.Ordinal);

        return items
            .Where(i => validNos.Contains(i.OrderNo))
            .Select(i =>
            {
                var netQty = Math.Max(0m, i.Quantity - i.ReturnQuantity);
                var sales = PosMath.RoundHalfUp(i.SalePrice * netQty);
                var cost = PosMath.RoundHalfUp(i.PurchasePrice * netQty);
                return (i.GoodsId, i.GoodsName, i.GoodsBarcode, NetQty: netQty, Sales: sales, Cost: cost);
            })
            .Where(x => x.NetQty > 0m)
            .GroupBy(x => new { x.GoodsId, x.GoodsName, x.GoodsBarcode })
            .Select(g =>
            {
                var qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQty), PosMath.QuantityScale);
                var sales = PosMath.RoundHalfUp(g.Sum(x => x.Sales));
                var cost = PosMath.RoundHalfUp(g.Sum(x => x.Cost));
                var profit = PosMath.RoundHalfUp(sales - cost);
                var margin = sales > 0m ? PosMath.RoundHalfUp(profit / sales * 100m, 1) : 0m;
                return new { g.Key.GoodsId, g.Key.GoodsName, g.Key.GoodsBarcode, qty, sales, cost, profit, margin };
            })
            .OrderByDescending(x => x.profit)
            .ThenByDescending(x => x.sales)
            .Take(50)
            .Select((x, idx) => new ProfitRankingItemDto(idx + 1, x.GoodsId, x.GoodsName, x.GoodsBarcode, x.qty, x.sales, x.cost, x.profit, x.margin))
            .ToList();
    }

    // ==================== 5. 毛利快照审计 ====================

    public async Task<GrossMarginAuditPageDto> GetGrossMarginAuditAsync(string? keyword, bool anomalyOnly, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = (await db.ListSalesOrdersAsync(ct)).ToDictionary(x => x.OrderNo, StringComparer.Ordinal);
        var items = await db.ListSalesOrderItemsAsync(ct);

        var rows = items
            .Where(i => orders.ContainsKey(i.OrderNo))
            .Select(i =>
            {
                var ord = orders[i.OrderNo];
                var unitProfit = PosMath.RoundHalfUp(i.SalePrice - i.PurchasePrice);
                var margin = i.SalePrice > 0m ? PosMath.RoundHalfUp(unitProfit / i.SalePrice * 100m, 2) : 0m;
                var missingCost = i.PurchasePrice <= 0m;
                var negativeProfit = !missingCost && unitProfit < 0m;
                return new GrossMarginAuditItemDto(
                    ord.PaymentTime, i.OrderNo, i.GoodsId, i.GoodsName,
                    i.GoodsPrice, i.SalePrice, i.PurchasePrice, i.Quantity,
                    unitProfit, margin, missingCost, negativeProfit);
            })
            .OrderByDescending(x => x.CreateTime)
            .ToList();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            rows = rows.Where(x =>
                x.OrderNo.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var anomalyCount = rows.Count(x => x.IsAnomaly);
        if (anomalyOnly) rows = rows.Where(x => x.IsAnomaly).ToList();

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 10, 200);
        return new GrossMarginAuditPageDto(rows.Count, anomalyCount, rows.Skip((safePage - 1) * safeSize).Take(safeSize).ToList());
    }

    // ==================== 6. 支付渠道占比分析 ====================

    public async Task<PayChannelAnalysisDto> GetPayChannelAnalysisAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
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

    // ==================== 9. 经营业绩汇总报表（日/周/月） ====================

    public async Task<PerformanceReportDto> GetPerformanceReportAsync(DateTime startDateLocal, DateTime endDateLocal, string dimension = "DAILY", CancellationToken ct = default)
    {
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;
        var dim = (dimension ?? "DAILY").Trim().ToUpperInvariant();

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var effective = (await db.ListSalesOrdersAsync(ct))
            .Where(o => IsEffective(o.Status))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();

        var rows = effective
            .GroupBy(o => FormatPeriodKey(o.PaymentTime.ToLocalTime().Date, dim))
            .OrderByDescending(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var recv = PosMath.RoundHalfUp(g.Sum(o => o.TotalAmount));
                var net = PosMath.RoundHalfUp(g.Sum(o => o.FinalSalesAmount));
                var cost = PosMath.RoundHalfUp(g.Sum(o => o.CostAmount));
                var profit = PosMath.RoundHalfUp(net - cost);
                var margin = net > 0m ? PosMath.RoundHalfUp(profit / net * 100m, 1) : 0m;
                return new PerformanceReportRowDto(g.Key, g.Count(), recv, net, cost, profit, margin);
            })
            .ToList();

        var totOrders = rows.Sum(r => r.OrderCount);
        var totRecv = PosMath.RoundHalfUp(rows.Sum(r => r.ReceivableAmount));
        var totNet = PosMath.RoundHalfUp(rows.Sum(r => r.NetSalesAmount));
        var totCost = PosMath.RoundHalfUp(rows.Sum(r => r.CostAmount));
        var totProfit = PosMath.RoundHalfUp(totNet - totCost);
        var overallMargin = totNet > 0m ? PosMath.RoundHalfUp(totProfit / totNet * 100m, 1) : 0m;

        return new PerformanceReportDto(dim, startDay, endDay, rows, totOrders, totRecv, totNet, totCost, totProfit, overallMargin);
    }

    // ==================== 10. 客流时段分析（1:1 28天采样日均 + 建议空闲窗口） ====================

    public async Task<List<TrafficBucketDto>> GetTrafficAnalysisAsync(int? dayOfWeekIso = null, CancellationToken ct = default)
    {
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

    // ==================== 内部辅助 ====================

    private static DashboardPeriodKpiDto BuildPeriodKpi(List<SalesOrder> current, List<SalesOrder>? baseline, decimal divisor)
    {
        var sales = PosMath.RoundHalfUp(current.Sum(o => o.FinalSalesAmount));
        var profit = PosMath.RoundHalfUp(sales - current.Sum(o => o.CostAmount));
        var orders = current.Count;
        var aov = orders > 0 ? PosMath.RoundHalfUp(sales / orders) : 0m;

        if (baseline is null)
        {
            return new DashboardPeriodKpiDto(sales, profit, aov, orders, null, null, null, null);
        }

        var bSales = baseline.Sum(o => o.FinalSalesAmount) / divisor;
        var bProfit = (baseline.Sum(o => o.FinalSalesAmount) - baseline.Sum(o => o.CostAmount)) / divisor;
        var bOrders = baseline.Count / divisor;
        var bAov = baseline.Count > 0 ? baseline.Sum(o => o.FinalSalesAmount) / baseline.Count : 0m;

        return new DashboardPeriodKpiDto(
            sales, profit, aov, orders,
            CalcTrendPercent(sales, bSales),
            CalcTrendPercent(profit, bProfit),
            CalcTrendPercent(aov, bAov),
            CalcTrendPercent(orders, bOrders));
    }

    private static decimal? CalcTrendPercent(decimal current, decimal baseline)
    {
        if (baseline <= 0m) return null;
        return PosMath.RoundHalfUp((current - baseline) / baseline * 100m, 1);
    }

    private static List<DailyFinancePointDto> BuildDailyPoints(DateTime startDay, DateTime endDay, List<SalesOrder> orders, List<SalesOrderPay> pays, List<RechargeOrder> recharges)
    {
        var days = new List<DateTime>();
        for (var d = startDay; d <= endDay; d = d.AddDays(1)) days.Add(d);

        var orderByDay = orders
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .GroupBy(o => o.PaymentTime.ToLocalTime().Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        var paysByOrder = pays.GroupBy(p => p.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var rechargeByDay = recharges
            .Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m)
            .Where(r => { var d = r.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .GroupBy(r => r.CreateTime.ToLocalTime().Date)
            .ToDictionary(g => g.Key, g => PosMath.RoundHalfUp(g.Sum(x => x.RealAmount)));

        return days.Select(d =>
        {
            orderByDay.TryGetValue(d, out var dayOrds);
            dayOrds ??= [];
            var eff = dayOrds.Where(o => IsEffective(o.Status)).ToList();
            var netSales = PosMath.RoundHalfUp(eff.Sum(o => o.FinalSalesAmount));
            var cost = PosMath.RoundHalfUp(eff.Sum(o => o.CostAmount));
            var payAmt = PosMath.RoundHalfUp(dayOrds.Where(o => o.Status != SalesOrder.StatusClosed).Sum(o => o.PayAmount));
            var refund = PosMath.RoundHalfUp(Math.Max(0m, payAmt - netSales));
            rechargeByDay.TryGetValue(d, out var rec);

            var dayPays = eff.SelectMany(o => paysByOrder.TryGetValue(o.OrderNo, out var list) ? list : []).ToList();
            var scanPay = PosMath.RoundHalfUp(dayPays.Where(p => IsCode(p.PayMethodCode, "AGGREGATE")).Sum(p => p.PayAmount));
            var cashPay = PosMath.RoundHalfUp(dayPays.Where(p => IsCode(p.PayMethodCode, "CASH")).Sum(p => p.PayAmount));
            var totalInflow = PosMath.RoundHalfUp(scanPay + cashPay + rec);

            return new DailyFinancePointDto(d.ToString("MM-dd"), netSales, PosMath.RoundHalfUp(netSales - cost), rec, refund, eff.Count, scanPay, cashPay, totalInflow);
        }).ToList();
    }

    private static List<DailyFinancePointDto> BuildMonthlyPoints(int year, List<SalesOrder> orders, List<RechargeOrder> recharges)
    {
        return Enumerable.Range(1, 12).Select(m =>
        {
            var eff = orders.Where(o => IsEffective(o.Status) && o.PaymentTime.ToLocalTime().Year == year && o.PaymentTime.ToLocalTime().Month == m).ToList();
            var net = PosMath.RoundHalfUp(eff.Sum(o => o.FinalSalesAmount));
            var cost = PosMath.RoundHalfUp(eff.Sum(o => o.CostAmount));
            var rec = PosMath.RoundHalfUp(recharges.Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m && r.CreateTime.ToLocalTime().Year == year && r.CreateTime.ToLocalTime().Month == m).Sum(r => r.RealAmount));
            return new DailyFinancePointDto($"{m:D2}月", net, PosMath.RoundHalfUp(net - cost), rec, 0m, eff.Count);
        }).ToList();
    }

    private static List<DailyFinancePointDto> BuildRecentMonthsPoints(DateTime today, int count, List<SalesOrder> orders, List<RechargeOrder> recharges)
    {
        var anchor = new DateTime(today.Year, today.Month, 1).AddMonths(-(count - 1));
        return Enumerable.Range(0, count).Select(i =>
        {
            var mStart = anchor.AddMonths(i);
            var eff = orders.Where(o => IsEffective(o.Status) && o.PaymentTime.ToLocalTime().Year == mStart.Year && o.PaymentTime.ToLocalTime().Month == mStart.Month).ToList();
            var net = PosMath.RoundHalfUp(eff.Sum(o => o.FinalSalesAmount));
            var cost = PosMath.RoundHalfUp(eff.Sum(o => o.CostAmount));
            var rec = PosMath.RoundHalfUp(recharges.Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m && r.CreateTime.ToLocalTime().Year == mStart.Year && r.CreateTime.ToLocalTime().Month == mStart.Month).Sum(r => r.RealAmount));
            return new DailyFinancePointDto(mStart.ToString("yy-MM"), net, PosMath.RoundHalfUp(net - cost), rec, 0m, eff.Count);
        }).ToList();
    }

    private static List<PayChannelItemDto> BuildPayChannelBreakdown(List<SalesOrderPay> pays, decimal rechargeCash)
    {
        var grouped = pays
            .GroupBy(p =>
            {
                if (IsCode(p.PayMethodCode, "CASH")) return ("CASH", "现金收银");
                if (IsCode(p.PayMethodCode, "BALANCE")) return ("BALANCE", "会员余额");
                var tag = string.IsNullOrWhiteSpace(p.PayTag) ? "AGGREGATE" : p.PayTag.Trim().ToUpperInvariant();
                return (tag, ResolvePayTagName(tag));
            })
            .Select(g => (Code: g.Key.Item1, Name: g.Key.Item2, Amount: PosMath.RoundHalfUp(g.Sum(x => x.PayAmount)), Count: g.Count()))
            .ToList();

        if (rechargeCash > 0m)
        {
            grouped.Add(("RECHARGE", "会员充值实收", PosMath.RoundHalfUp(rechargeCash), 1));
        }

        var total = grouped.Sum(x => x.Amount);
        return grouped
            .Where(x => x.Amount > 0m)
            .OrderByDescending(x => x.Amount)
            .Select(x => new PayChannelItemDto(x.Code, x.Name, x.Amount, total > 0m ? PosMath.RoundHalfUp(x.Amount / total * 100m, 1) : 0m, x.Count))
            .ToList();
    }

    private static string FormatPeriodKey(DateTime day, string dim) => dim switch
    {
        "MONTHLY" => day.ToString("yyyy-MM"),
        "WEEKLY" => $"{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):D2}",
        _ => day.ToString("yyyy-MM-dd")
    };

    private static int ToIsoDayOfWeek(DayOfWeek dow) => dow == DayOfWeek.Sunday ? 7 : (int)dow;
    private static bool IsEffective(string? s) => (s ?? "").Trim().ToUpperInvariant() is SalesOrder.StatusPaid or SalesOrder.StatusPartialRefunded;
    private static bool IsCode(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private static string ResolvePayTagName(string tag) => tag.ToUpperInvariant() switch
    {
        "WECHAT" => "微信支付",
        "ALIPAY" => "支付宝",
        "NONGXIN" => "农信扫码",
        "ABC" => "农行扫码",
        "WEIDIAN" => "微店支付",
        "AGGREGATE" => "聚合扫码",
        _ => $"其他渠道({tag})"
    };
}
