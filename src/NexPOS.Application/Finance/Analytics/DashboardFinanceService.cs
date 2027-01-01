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

/// <summary>首页仪表盘与今日财务大屏子服务。</summary>
internal sealed class DashboardFinanceService(
    IPersistenceSessionFactory sessionFactory,
    CurrentUserSession? currentUser)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly CurrentUserSession? _currentUser = currentUser;

    // ==================== 1. 首页仪表盘（1:1 对齐 dashboard/index.vue） ====================

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(string timeRange = "today", CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser, allowCashier: true);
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
        EnsureFinancePermission(_currentUser);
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
        // DEF-034: 统一使用扣找零后的 NetAmount，落实 D-01
        var externalSales = dayPays.Where(p => !IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.NetAmount);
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

}