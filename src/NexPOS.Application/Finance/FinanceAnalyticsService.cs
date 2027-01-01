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

namespace NexPOS.Application.Finance;

/// <summary>
/// R3.8 财务、交接班与决策看板统一核算服务（1:1 复刻旧版 Money-POS 全口径财务公式）。
/// </summary>
public sealed class FinanceAnalyticsService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly CurrentUserSession? _currentUser;
    private readonly WanxiangStorageOptions? _storage;

    public FinanceAnalyticsService(
        IPersistenceSessionFactory sessionFactory,
        CurrentUserSession? currentUser = null,
        WanxiangStorageOptions? storage = null)
    {
        _sessionFactory = sessionFactory;
        _currentUser = currentUser;
        _storage = storage;
    }

    /// <summary>DEF-029: Application 层财务访问权限二次校验（允许 OrderList 或 PosCashier 查交接班）。</summary>
    private void EnsureFinancePermission(bool allowCashier = false)
    {
        if (_currentUser is null)
        {
            return;
        }

        _currentUser.EnsureAuthenticated();

        if (_currentUser.Current!.IsAdmin ||
            _currentUser.HasPermission(PermissionCatalog.OrderList) ||
            (allowCashier && _currentUser.HasPermission(PermissionCatalog.PosCashier)))
        {
            return;
        }

        throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有查看财务报表的权限。");
    }

    // ==================== 1. 首页仪表盘（1:1 对齐 dashboard/index.vue） ====================

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(string timeRange = "today", CancellationToken ct = default)
    {
        EnsureFinancePermission(allowCashier: true);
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
        EnsureFinancePermission();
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

    // ==================== 3. 交接班对账单 ====================

    /// <summary>获取交接班默认起止时间：有上次交班记录则从上次交班起算，否则从首笔营业订单或今日 00:00 起算。</summary>
    public async Task<(DateTime StartLocal, DateTime EndLocal, DateTime? LastHandoverLocal, string? LastOperator)> GetShiftHandoverDefaultsAsync(CancellationToken ct = default)
    {
        EnsureFinancePermission(allowCashier: true);
        var nowLocal = DateTime.Now;
        var state = ReadShiftHandoverState();
        if (state is not null)
        {
            return (state.LastHandoverTimeLocal, nowLocal, state.LastHandoverTimeLocal, state.LastOperator);
        }

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var earliest = orders
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Select(o => (DateTime?)o.PaymentTime.ToLocalTime())
            .Min();
        var startLocal = earliest ?? DateTime.Today;
        return (startLocal, nowLocal, null, null);
    }

    /// <summary>确认交接班并持久化本次交班截止时间，供下次交接班自动续接起算。</summary>
    public Task ConfirmShiftHandoverAsync(DateTime handoverEndLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(allowCashier: true);
        var op = _currentUser?.Current?.Username ?? "system";
        WriteShiftHandoverState(new ShiftHandoverStateRecord(handoverEndLocal, op, DateTime.Now));
        return Task.CompletedTask;
    }

    private sealed record ShiftHandoverStateRecord(DateTime LastHandoverTimeLocal, string LastOperator, DateTime RecordedAtLocal);

    private string? GetShiftStatePath()
        => _storage is null ? null : Path.Combine(_storage.DataDirectory, "shift-handover-state.json");

    private ShiftHandoverStateRecord? ReadShiftHandoverState()
    {
        var path = GetShiftStatePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ShiftHandoverStateRecord>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private void WriteShiftHandoverState(ShiftHandoverStateRecord record)
    {
        var path = GetShiftStatePath();
        if (string.IsNullOrWhiteSpace(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(record));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public async Task<ShiftHandoverDto> GetShiftHandoverAsync(
        DateTime shiftStartLocal,
        DateTime? shiftEndLocal = null,
        string? cashierName = null,
        CancellationToken ct = default)
    {
        EnsureFinancePermission(allowCashier: true);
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

        var recharges = await db.ListRechargeOrdersAsync(ct);
        var memberLogs = filterCashier is not null ? await db.ListMemberLogsAsync(ct) : [];
        var rechargeOperatorByNo = memberLogs
            .Where(l => !string.IsNullOrWhiteSpace(l.OrderNo) && !string.IsNullOrWhiteSpace(l.CreateBy))
            .GroupBy(l => l.OrderNo!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CreateBy!, StringComparer.Ordinal);

        // DEF-029: 按收银员筛选交接班时，同步按操作人过滤储值充值单
        var shiftRecharges = recharges
            .Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m)
            .Where(r => { var t = r.CreateTime.ToLocalTime(); return t >= shiftStartLocal && t <= endLocal; })
            .Where(r => filterCashier is null ||
                        (rechargeOperatorByNo.TryGetValue(r.OrderNo, out var op) &&
                         op.Contains(filterCashier, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // DEF-035: 纳入当班金额权益提货外部补差实收（保留批次全部行，防止多品首行 MakeupPayAmount=0 但携整单 PaymentsJson 被误滤）
        var shiftPickups = (await db.ListMemberAmountPickupsAsync(null, ct))
            .Where(p => p.Status != MemberAmountPickup.StatusRefunded)
            .Where(p => { var t = p.CreateTime.ToLocalTime(); return t >= shiftStartLocal && t <= endLocal; })
            .Where(p => filterCashier is null || (!string.IsNullOrWhiteSpace(p.OperatorName) && p.OperatorName.Contains(filterCashier, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var (pickupMakeupCash, pickupMakeupScan) = ExtractExternalMakeupPay(shiftPickups);

        var shiftOrderNos = shiftOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var shiftEffective = shiftOrders.Where(o => IsEffective(o.Status)).ToList();
        var shiftPays = pays.Where(p => shiftOrderNos.Contains(p.OrderNo)).ToList();

        // DEF-034 / STAB-20 / A-04: 交接班统一按扣找零后的 NetAmount 统计，并完整纳入金额权益提货现金/扫码补差实收
        var cashPay = PosMath.RoundHalfUp(shiftPays.Where(p => IsCode(p.PayMethodCode, "CASH")).Sum(p => p.NetAmount) + pickupMakeupCash);
        var balancePay = PosMath.RoundHalfUp(shiftPays.Where(p => IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.NetAmount));
        var scanPays = shiftPays.Where(p => IsCode(p.PayMethodCode, "AGGREGATE")).ToList();
        var scanPay = PosMath.RoundHalfUp(scanPays.Sum(p => p.NetAmount) + pickupMakeupScan);

        var scanBreakdown = scanPays
            .GroupBy(p => string.IsNullOrWhiteSpace(p.PayTag) ? "OTHER" : p.PayTag.Trim().ToUpperInvariant())
            .Select(g =>
            {
                var amt = PosMath.RoundHalfUp(g.Sum(x => x.NetAmount));
                var pct = scanPay > 0m ? PosMath.RoundHalfUp(amt / scanPay * 100m, 1) : 0m;
                return new PayChannelItemDto(g.Key, ResolvePayTagName(g.Key), amt, pct, g.Count());
            })
            .OrderByDescending(x => x.Amount)
            .ToList();
        if (pickupMakeupScan > 0m)
        {
            var pct = scanPay > 0m ? PosMath.RoundHalfUp(pickupMakeupScan / scanPay * 100m, 1) : 0m;
            scanBreakdown.Add(new PayChannelItemDto("BENEFIT_MAKEUP", "权益提货扫码补差", pickupMakeupScan, pct, shiftPickups.Count));
        }

        var grossReceived = PosMath.RoundHalfUp(cashPay + scanPay + balancePay);
        var allPaysByOrder = pays.GroupBy(p => p.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // DEF-036 / STAB-20: 优先按防篡改退款审计日志（PARTIAL_REFUND / FULL_REFUND）精确归属每笔退款的发生时间、金额与实际退款操作员，
        // 彻底避免跨班次“先部分退、后整单退”重复扣减；对无结构化日志的历史迁移订单自动回退至订单级口径。
        var allRefundedCandidates = orders
            .Where(o => o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn)
            .ToList();

        decimal refundAmount = 0m;
        decimal cashRefund = 0m;
        foreach (var ord in allRefundedCandidates)
        {
            var logs = await db.ListOrderLogsByOrderIdAsync(ord.Id, ct);
            var parsedRefundEvents = new List<(DateTime LocalTime, string Operator, decimal Amount)>();
            foreach (var log in logs)
            {
                if (TryParseRefundLogAmount(log.Description, out var evtAmt) && evtAmt > 0m)
                {
                    parsedRefundEvents.Add((log.CreateTime.ToLocalTime(), log.CreateBy ?? string.Empty, evtAmt));
                }
            }

            decimal ordRefundInShift = 0m;
            if (parsedRefundEvents.Count > 0)
            {
                ordRefundInShift = PosMath.RoundHalfUp(parsedRefundEvents
                    .Where(ev => ev.LocalTime >= shiftStartLocal && ev.LocalTime <= endLocal)
                    .Where(ev => filterCashier is null || ev.Operator.Contains(filterCashier, StringComparison.OrdinalIgnoreCase))
                    .Sum(ev => ev.Amount));
            }
            else
            {
                var refundLocal = ResolveRefundTimeLocal(ord);
                var inShift = refundLocal >= shiftStartLocal && refundLocal <= endLocal;
                var cashierHit = filterCashier is null || (!string.IsNullOrWhiteSpace(ord.CreateBy) && ord.CreateBy.Contains(filterCashier, StringComparison.OrdinalIgnoreCase));
                if (inShift && cashierHit)
                {
                    ordRefundInShift = ord.Status is SalesOrder.StatusRefunded or SalesOrder.StatusReturn
                        ? ord.PayAmount
                        : Math.Max(0m, ord.PayAmount - ord.FinalSalesAmount);
                }
            }

            if (ordRefundInShift <= 0m) continue;
            refundAmount = PosMath.RoundHalfUp(refundAmount + ordRefundInShift);
            if (!allPaysByOrder.TryGetValue(ord.OrderNo, out var oPays) || oPays.Count == 0) continue;
            var oCash = oPays.Where(p => IsCode(p.PayMethodCode, "CASH")).Sum(p => p.NetAmount);
            var oTot = oPays.Sum(p => p.NetAmount);
            if (oCash > 0m && oTot > 0m)
            {
                cashRefund += PosMath.RoundHalfUp(ordRefundInShift * (oCash / oTot));
            }
        }
        cashRefund = PosMath.RoundHalfUp(cashRefund);
        var netIncome = PosMath.RoundHalfUp(grossReceived - refundAmount);

        // 现金退款估算（按退款单中现金支付占比或整单现金退回）与当班储值收款
        var rechargeCash = PosMath.RoundHalfUp(shiftRecharges
            .Where(r => !string.IsNullOrWhiteSpace(r.Remark) &&
                (r.Remark.Contains("现金", StringComparison.OrdinalIgnoreCase) || r.Remark.Contains("CASH", StringComparison.OrdinalIgnoreCase)))
            .Sum(r => r.RealAmount));
        var rechargeTotal = PosMath.RoundHalfUp(shiftRecharges.Sum(r => r.RealAmount));
        var rechargeScan = PosMath.RoundHalfUp(Math.Max(0m, rechargeTotal - rechargeCash));

        var expectedCashDrawer = PosMath.RoundHalfUp(cashPay + rechargeCash - cashRefund);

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
            memberCouponPay, voucherCount, voucherDiscount, waivedCoupon, manualDiscount,
            rechargeCash, rechargeScan, rechargeTotal, cashRefund, expectedCashDrawer);
    }

    // ==================== 4. 商品毛利排行（FM-01 修正：统一使用实际成交价与整单优惠分摊口径） ====================

    public async Task<List<ProfitRankingItemDto>> GetProfitRankingAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission();
        var report = await GetProductProfitReportAsync(startDateLocal, endDateLocal, page: 1, pageSize: 50, ct: ct);
        return report.Top50Ranking
            .Select((x, idx) => new ProfitRankingItemDto(idx + 1, x.GoodsId, x.GoodsName, x.GoodsBarcode, x.NetQuantity, x.NetSales, x.Cost, x.Profit, x.MarginPercent))
            .ToList();
    }

    // ==================== 5. 毛利快照审计（FM-01 修正：吊牌价=SalePrice，实际成交价=GoodsPrice） ====================

    public async Task<GrossMarginAuditPageDto> GetGrossMarginAuditAsync(string? keyword, bool anomalyOnly, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        EnsureFinancePermission();
        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = (await db.ListSalesOrdersAsync(ct)).ToDictionary(x => x.OrderNo, StringComparer.Ordinal);
        var items = await db.ListSalesOrderItemsAsync(ct);

        var rows = items
            .Where(i => orders.ContainsKey(i.OrderNo))
            .Select(i =>
            {
                var ord = orders[i.OrderNo];
                var actualPrice = i.GoodsPrice;
                var tagPrice = i.SalePrice > 0m ? i.SalePrice : i.GoodsPrice;
                var unitProfit = PosMath.RoundHalfUp(actualPrice - i.PurchasePrice);
                var margin = actualPrice > 0m ? PosMath.RoundHalfUp(unitProfit / actualPrice * 100m, 2) : 0m;
                var missingCost = i.PurchasePrice <= 0m;
                var negativeProfit = !missingCost && unitProfit < 0m;
                return new GrossMarginAuditItemDto(
                    ord.PaymentTime, i.OrderNo, i.GoodsId, i.GoodsName,
                    tagPrice, actualPrice, i.PurchasePrice, i.Quantity,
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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
        EnsureFinancePermission();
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

    // ==================== 12. 财务总览（FM-03：区间销售利润 + 资金流动 + 会员资产分离展示） ====================

    public async Task<FinanceOverviewDto> GetFinanceOverviewAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission();
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);
        var amountRights = await db.ListMemberAmountRightsAsync(ct);
        var members = await db.ListMembersAsync(ct);
        var memberLogs = await db.ListMemberLogsAsync(ct);
        var stockLogs = await db.ListStockLogsAsync(ct);
        var opEntries = await db.ListOperatingEntriesAsync(startDay, endDay, null, null, ct);
        var payTagMap = await LoadPayTagMapAsync(db, ct);

        var rangeOrders = orders
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var rangeEffective = rangeOrders.Where(o => IsEffective(o.Status)).ToList();
        var rangeEffectiveNos = rangeEffective.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var rangeAllNos = rangeOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);

        var totalAmount = PosMath.RoundHalfUp(rangeOrders.Sum(o => o.TotalAmount));
        var actualCouponDeduct = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.ActualCouponDeduct));
        var waivedCoupon = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.WaivedCouponAmount));
        var voucherAmount = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.UseVoucherAmount));
        var manualDiscount = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.ManualDiscountAmount));
        var payAmount = PosMath.RoundHalfUp(rangeOrders.Sum(o => o.PayAmount));
        var salesNetRevenue = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.FinalSalesAmount));
        var refundAmount = PosMath.RoundHalfUp(Math.Max(0m, payAmount - salesNetRevenue));
        var salesCost = PosMath.RoundHalfUp(rangeEffective.Sum(o => o.CostAmount));
        var salesGrossProfit = PosMath.RoundHalfUp(salesNetRevenue - salesCost);
        var salesGrossMargin = salesNetRevenue > 0m ? PosMath.RoundHalfUp(salesGrossProfit / salesNetRevenue * 100m, 2) : 0m;

        var missingCostCount = items.Count(i =>
            rangeEffectiveNos.Contains(i.OrderNo) && (i.Quantity - i.ReturnQuantity) > 0m && i.PurchasePrice <= 0m);

        var otherIncome = PosMath.RoundHalfUp(opEntries.Where(x => x.Direction == OperatingCategory.DirectionIncome).Sum(x => x.Amount));
        var operatingExpense = PosMath.RoundHalfUp(opEntries.Where(x => x.Direction == OperatingCategory.DirectionExpense).Sum(x => x.Amount));
        var hasExpenseRecorded = opEntries.Any(x => x.Direction == OperatingCategory.DirectionExpense);
        var inventoryNetLoss = ComputeInventoryNetLoss(stockLogs, startDay, endDay);
        var operatingProfit = PosMath.RoundHalfUp(salesGrossProfit + otherIncome - operatingExpense - inventoryNetLoss);

        // 资金与会员资产
        var effectivePays = pays.Where(p => rangeEffectiveNos.Contains(p.OrderNo)).ToList();
        var allRangePays = pays.Where(p => rangeAllNos.Contains(p.OrderNo)).ToList();
        var salesExternalInflow = PosMath.RoundHalfUp(allRangePays.Where(p => !IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.NetAmount));
        var balanceConsume = PosMath.RoundHalfUp(effectivePays.Where(p => IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.NetAmount));
        var rechargeAmount = PosMath.RoundHalfUp(recharges
            .Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m)
            .Where(r => { var d = r.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .Sum(r => r.RealAmount));
        // DEF-030: 排除已作废权益包，并剔除余额支付仅统计外部实收
        var equityPackageAmount = PosMath.RoundHalfUp(amountRights
            .Where(r => r.Status != MemberAmountRight.StatusCancelled && r.PayAmount > 0m)
            .Where(r => { var d = r.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .Sum(ExtractExternalAmountRightPay));

        // DEF-035: 纳入金额权益提货外部补差实收（保留批次全部行以免丢弃首行 PaymentsJson）
        var rangePickups = (await db.ListMemberAmountPickupsAsync(null, ct))
            .Where(p => p.Status != MemberAmountPickup.StatusRefunded)
            .Where(p => { var d = p.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var (makeupCash, makeupScan) = ExtractExternalMakeupPay(rangePickups);
        var pickupExternalMakeup = PosMath.RoundHalfUp(makeupCash + makeupScan);

        var externalInflow = PosMath.RoundHalfUp(salesExternalInflow + rechargeAmount + equityPackageAmount + pickupExternalMakeup);
        // DEF-036: 外部资金退款按实际退款发生日归属当期（涵盖跨日退款，不再污染原下单历史期间）
        var rangeRefundOrders = orders
            .Where(o => o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn)
            .Where(o => { var d = ResolveRefundTimeLocal(o).Date; return d >= startDay && d <= endDay; })
            .ToList();
        var externalRefund = ComputeExternalRefund(rangeRefundOrders, pays);
        var externalNetInflow = PosMath.RoundHalfUp(externalInflow - externalRefund);

        var (endingBalance, isHistorical) = ComputeEndingMemberBalance(members, memberLogs, endDay);

        // 趋势序列（单日查看时展示近 7 日，区间查看展示区间按日/按月）
        var trendStart = startDay == endDay ? endDay.AddDays(-6) : startDay;
        var trendSeries = (endDay - trendStart).TotalDays > 90
            ? BuildRangeMonthlyPoints(trendStart, endDay, orders, recharges)
            : BuildDailyPoints(trendStart, endDay, orders, pays, recharges);

        var payBreakdown = BuildPayChannelBreakdownWithMap(effectivePays, rechargeAmount, equityPackageAmount, payTagMap);

        return new FinanceOverviewDto(
            startDay, endDay,
            salesNetRevenue, salesCost, salesGrossProfit, salesGrossMargin,
            otherIncome, operatingExpense, inventoryNetLoss, operatingProfit,
            hasExpenseRecorded, missingCostCount,
            externalInflow, externalRefund, externalNetInflow,
            endingBalance, isHistorical, rechargeAmount, balanceConsume, equityPackageAmount,
            totalAmount, actualCouponDeduct, waivedCoupon, voucherAmount, manualDiscount, payAmount, refundAmount,
            trendSeries, payBreakdown);
    }

    // ==================== 13. 资金流水分析（FM-03：外部资金流水 / 销售支付构成双页签） ====================

    public async Task<FundFlowAnalysisDto> GetFundFlowAnalysisAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        string? bizTypeFilter = null,
        string? channelFilter = null,
        CancellationToken ct = default)
    {
        EnsureFinancePermission();
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var pays = await db.ListSalesOrderPaysAsync(ct);
        var recharges = await db.ListRechargeOrdersAsync(ct);
        var amountRights = await db.ListMemberAmountRightsAsync(ct);
        var payTagMap = await LoadPayTagMapAsync(db, ct);

        var rangeOrders = orders
            .Where(o => o.Status != SalesOrder.StatusClosed)
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var effectiveOrders = rangeOrders.Where(o => IsEffective(o.Status)).ToList();
        var effectiveNos = effectiveOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var allNos = rangeOrders.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);

        var allRangePays = pays.Where(p => allNos.Contains(p.OrderNo)).ToList();
        var effectivePays = pays.Where(p => effectiveNos.Contains(p.OrderNo)).ToList();

        // Tab 1: 外部资金流水（按业务来源 + 支付渠道分组，会员余额消费属于内部核销不计入；DEF-036 外部退款按退款日归属）
        var flowRows = new List<ExternalFundFlowRowDto>();
        var rangeRefundOrders = orders
            .Where(o => o.Status is SalesOrder.StatusRefunded or SalesOrder.StatusPartialRefunded or SalesOrder.StatusReturn)
            .Where(o => { var d = ResolveRefundTimeLocal(o).Date; return d >= startDay && d <= endDay; })
            .ToList();
        var refundByChannel = ComputeExternalRefundByChannel(rangeRefundOrders, pays, payTagMap);

        var externalSalesGroups = allRangePays
            .Where(p => !IsCode(p.PayMethodCode, "BALANCE"))
            .GroupBy(p => ResolveChannelKeyAndName(p, payTagMap))
            .Select(g =>
            {
                var inflow = PosMath.RoundHalfUp(g.Sum(x => x.NetAmount));
                refundByChannel.TryGetValue(g.Key.Code, out var outflow);
                return new ExternalFundFlowRowDto(g.Key.Code, g.Key.Name, "商品销售收款", inflow, outflow, PosMath.RoundHalfUp(inflow - outflow), g.Count());
            })
            .ToList();
        // 若存在仅发生跨日退款、当日无收款的外部渠道，补充纯流出流水行避免遗漏
        var existingSaleChannels = externalSalesGroups.Select(x => x.SourceCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (chCode, chOutflow) in refundByChannel)
        {
            if (chOutflow > 0m && !existingSaleChannels.Contains(chCode))
            {
                var chName = payTagMap.TryGetValue(chCode, out var lbl) ? lbl : ResolvePayTagName(chCode);
                externalSalesGroups.Add(new ExternalFundFlowRowDto(chCode, chName, "商品销售收款", 0m, chOutflow, -chOutflow, 0));
            }
        }
        flowRows.AddRange(externalSalesGroups);

        // 会员储值充值（外部资金流入，单列不混入销售收款）
        var rangeRecharges = recharges
            .Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m)
            .Where(r => { var d = r.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        if (rangeRecharges.Count > 0)
        {
            var recAmt = PosMath.RoundHalfUp(rangeRecharges.Sum(x => x.RealAmount));
            if (recAmt > 0m)
            {
                flowRows.Add(new ExternalFundFlowRowDto("RECHARGE", "会员储值/购券充值", "会员储值充值", recAmt, 0m, recAmt, rangeRecharges.Count));
            }
        }

        // DEF-030: 品牌权益包售卖收款（排除已作废与内部余额支付）
        var rangeEquity = amountRights
            .Where(r => r.Status != MemberAmountRight.StatusCancelled && r.PayAmount > 0m)
            .Where(r => { var d = r.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        if (rangeEquity.Count > 0)
        {
            var eqAmt = PosMath.RoundHalfUp(rangeEquity.Sum(ExtractExternalAmountRightPay));
            if (eqAmt > 0m)
            {
                flowRows.Add(new ExternalFundFlowRowDto("EQUITY_PKG", "品牌权益包售卖", "权益包售卖", eqAmt, 0m, eqAmt, rangeEquity.Count));
            }
        }

        // DEF-035: 金额权益提货外部补差收款（保留批次全部行以免丢弃首行 PaymentsJson）
        var rangePickups = (await db.ListMemberAmountPickupsAsync(null, ct))
            .Where(p => p.Status != MemberAmountPickup.StatusRefunded)
            .Where(p => { var d = p.CreateTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToList();
        var (makeupCashFlow, makeupScanFlow) = ExtractExternalMakeupPay(rangePickups);
        var totalMakeupExt = PosMath.RoundHalfUp(makeupCashFlow + makeupScanFlow);
        if (totalMakeupExt > 0m)
        {
            flowRows.Add(new ExternalFundFlowRowDto("EQUITY_MAKEUP", "权益提货外部补差", "权益提货补差", totalMakeupExt, 0m, totalMakeupExt, rangePickups.Count));
        }

        // 过滤
        if (!string.IsNullOrWhiteSpace(bizTypeFilter) && !string.Equals(bizTypeFilter, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            flowRows = flowRows.Where(x => string.Equals(x.BizType, bizTypeFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(channelFilter) && !string.Equals(channelFilter, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            flowRows = flowRows.Where(x =>
                string.Equals(x.SourceCode, channelFilter, StringComparison.OrdinalIgnoreCase) ||
                x.SourceName.Contains(channelFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        flowRows = flowRows.OrderByDescending(x => x.InflowAmount).ToList();
        var totIn = PosMath.RoundHalfUp(flowRows.Sum(x => x.InflowAmount));
        var totOut = PosMath.RoundHalfUp(flowRows.Sum(x => x.OutflowAmount));
        var netIn = PosMath.RoundHalfUp(totIn - totOut);

        // Tab 2: 销售支付构成（会员余额 + 聚合扫码 + 现金，优惠与会员券核销单独展示不混入支付渠道占比）
        var salesPayChannels = BuildPayChannelBreakdownWithMap(effectivePays, 0m, 0m, payTagMap);
        var salesPayTotal = PosMath.RoundHalfUp(salesPayChannels.Sum(x => x.Amount));

        var couponDeduct = PosMath.RoundHalfUp(effectiveOrders.Sum(o => o.ActualCouponDeduct));
        var waivedCoupon = PosMath.RoundHalfUp(effectiveOrders.Sum(o => o.WaivedCouponAmount));
        var voucherDeduct = PosMath.RoundHalfUp(effectiveOrders.Sum(o => o.UseVoucherAmount));
        var manualDiscount = PosMath.RoundHalfUp(effectiveOrders.Sum(o => o.ManualDiscountAmount));

        var daily = BuildDailyPoints(startDay, endDay, orders, pays, recharges);

        return new FundFlowAnalysisDto(
            startDay, endDay,
            totIn, totOut, netIn, flowRows,
            salesPayTotal, salesPayChannels,
            couponDeduct, waivedCoupon, voucherDeduct, manualDiscount,
            daily);
    }

    // ==================== 14. 商品利润报表（FM-05：全部商品明细 + 分类/品牌汇总 + Top 50 排行） ====================

    public async Task<ProductProfitReportDto> GetProductProfitReportAsync(
        DateTime startDateLocal,
        DateTime endDateLocal,
        string? keyword = null,
        long? categoryId = null,
        long? brandId = null,
        string? profitFilter = null, // ALL / NEGATIVE / LOW_MARGIN / MISSING_COST
        string? sortBy = null,       // PROFIT_DESC / PROFIT_ASC / MARGIN_DESC / MARGIN_ASC / SALES_DESC
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        EnsureFinancePermission();
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var products = (await db.ListProductsAsync(ct)).ToDictionary(x => x.Id);
        var categories = (await db.ListProductCategoriesAsync(ct)).ToDictionary(x => x.Id, x => x.Name);
        var brands = (await db.ListProductBrandsAsync(ct)).ToDictionary(x => x.Id, x => x.Name);

        var apportioned = ApportionEffectiveOrderItems(orders, items, startDay, endDay);

        var skuGroups = apportioned
            .GroupBy(x => x.GoodsId)
            .Select(g =>
            {
                var first = g.First();
                products.TryGetValue(g.Key, out var prod);
                var catId = prod?.CategoryId ?? first.CategoryId;
                var catName = catId.HasValue && categories.TryGetValue(catId.Value, out var cn) ? cn : "未分类";
                var bId = prod?.BrandId ?? first.BrandId;
                var bName = bId.HasValue && brands.TryGetValue(bId.Value, out var bn) ? bn : "未设品牌";

                var qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQty), PosMath.QuantityScale);
                var sales = PosMath.RoundHalfUp(g.Sum(x => x.NetSales));
                var cost = PosMath.RoundHalfUp(g.Sum(x => x.Cost));
                var profit = PosMath.RoundHalfUp(sales - cost);
                var margin = sales > 0m ? PosMath.RoundHalfUp(profit / sales * 100m, 2) : 0m;
                var missingCost = g.Any(x => x.PurchasePrice <= 0m);
                return new
                {
                    GoodsId = g.Key,
                    first.GoodsName,
                    first.GoodsBarcode,
                    CategoryId = catId,
                    CategoryName = catName,
                    BrandId = bId,
                    BrandName = bName,
                    NetQuantity = qty,
                    NetSales = sales,
                    Cost = cost,
                    Profit = profit,
                    MarginPercent = margin,
                    HasMissingCost = missingCost
                };
            })
            .ToList();

        var totalNetSales = PosMath.RoundHalfUp(skuGroups.Sum(x => x.NetSales));
        var totalCost = PosMath.RoundHalfUp(skuGroups.Sum(x => x.Cost));
        var totalProfit = PosMath.RoundHalfUp(totalNetSales - totalCost);
        var overallMargin = totalNetSales > 0m ? PosMath.RoundHalfUp(totalProfit / totalNetSales * 100m, 2) : 0m;
        var missingCostSkuCount = skuGroups.Count(x => x.HasMissingCost);
        var negativeProfitSkuCount = skuGroups.Count(x => !x.HasMissingCost && x.Profit < 0m);

        var allRanked = skuGroups
            .OrderByDescending(x => x.Profit)
            .ThenByDescending(x => x.NetSales)
            .Select((x, idx) => new ProductProfitItemDto(
                idx + 1, x.GoodsId, x.GoodsName, x.GoodsBarcode,
                x.CategoryId, x.CategoryName, x.BrandId, x.BrandName,
                x.NetQuantity, x.NetSales, x.Cost, x.Profit, x.MarginPercent,
                totalProfit > 0m ? PosMath.RoundHalfUp(x.Profit / totalProfit * 100m, 2) : 0m,
                x.HasMissingCost))
            .ToList();

        var top50 = allRanked.Take(50).ToList();

        // 分类利润汇总
        var catSummaries = allRanked
            .GroupBy(x => new { x.CategoryId, x.CategoryName })
            .Select(g =>
            {
                var qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQuantity), PosMath.QuantityScale);
                var sales = PosMath.RoundHalfUp(g.Sum(x => x.NetSales));
                var cost = PosMath.RoundHalfUp(g.Sum(x => x.Cost));
                var profit = PosMath.RoundHalfUp(sales - cost);
                var margin = sales > 0m ? PosMath.RoundHalfUp(profit / sales * 100m, 2) : 0m;
                var contrib = totalProfit > 0m ? PosMath.RoundHalfUp(profit / totalProfit * 100m, 2) : 0m;
                return new ProductProfitGroupSummaryDto(g.Key.CategoryId, g.Key.CategoryName, g.Count(), qty, sales, cost, profit, margin, contrib);
            })
            .OrderByDescending(x => x.Profit)
            .ToList();

        // 品牌利润汇总
        var brandSummaries = allRanked
            .GroupBy(x => new { x.BrandId, x.BrandName })
            .Select(g =>
            {
                var qty = PosMath.RoundHalfUp(g.Sum(x => x.NetQuantity), PosMath.QuantityScale);
                var sales = PosMath.RoundHalfUp(g.Sum(x => x.NetSales));
                var cost = PosMath.RoundHalfUp(g.Sum(x => x.Cost));
                var profit = PosMath.RoundHalfUp(sales - cost);
                var margin = sales > 0m ? PosMath.RoundHalfUp(profit / sales * 100m, 2) : 0m;
                var contrib = totalProfit > 0m ? PosMath.RoundHalfUp(profit / totalProfit * 100m, 2) : 0m;
                return new ProductProfitGroupSummaryDto(g.Key.BrandId, g.Key.BrandName, g.Count(), qty, sales, cost, profit, margin, contrib);
            })
            .OrderByDescending(x => x.Profit)
            .ToList();

        // 全部明细过滤与排序
        IEnumerable<ProductProfitItemDto> filtered = allRanked;
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            filtered = filtered.Where(x =>
                x.GoodsName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.GoodsBarcode.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }
        if (categoryId.HasValue && categoryId.Value > 0)
        {
            filtered = filtered.Where(x => x.CategoryId == categoryId.Value);
        }
        if (brandId.HasValue && brandId.Value > 0)
        {
            filtered = filtered.Where(x => x.BrandId == brandId.Value);
        }
        filtered = (profitFilter ?? "ALL").Trim().ToUpperInvariant() switch
        {
            "NEGATIVE" => filtered.Where(x => !x.HasMissingCost && x.Profit < 0m),
            "LOW_MARGIN" => filtered.Where(x => !x.HasMissingCost && x.MarginPercent >= 0m && x.MarginPercent < 15m),
            "MISSING_COST" => filtered.Where(x => x.HasMissingCost),
            _ => filtered
        };
        filtered = (sortBy ?? "PROFIT_DESC").Trim().ToUpperInvariant() switch
        {
            "PROFIT_ASC" => filtered.OrderBy(x => x.Profit),
            "MARGIN_DESC" => filtered.OrderByDescending(x => x.MarginPercent),
            "MARGIN_ASC" => filtered.OrderBy(x => x.MarginPercent),
            "SALES_DESC" => filtered.OrderByDescending(x => x.NetSales),
            _ => filtered.OrderByDescending(x => x.Profit).ThenByDescending(x => x.NetSales)
        };

        var filteredList = filtered.ToList();
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 10, 200);
        var paged = filteredList.Skip((safePage - 1) * safeSize).Take(safeSize).ToList();

        return new ProductProfitReportDto(
            startDay, endDay,
            allRanked.Count, filteredList.Count,
            missingCostSkuCount, negativeProfitSkuCount,
            totalNetSales, totalCost, totalProfit, overallMargin,
            paged, catSummaries, brandSummaries, top50);
    }

    // ==================== 15. 经营利润报表（FM-07：销售毛利 + 其他收入 - 经营费用 - 库存净损失） ====================

    public async Task<OperatingProfitReportDto> GetOperatingProfitReportAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission();
        var startDay = startDateLocal.Date;
        var endDay = endDateLocal.Date < startDay ? startDay : endDateLocal.Date;
        var (prevStart, prevEnd) = ResolvePreviousPeriod(startDay, endDay);

        await using var db = await _sessionFactory.CreateSessionAsync(ct);
        var orders = await db.ListSalesOrdersAsync(ct);
        var items = await db.ListSalesOrderItemsAsync(ct);
        var stockLogs = await db.ListStockLogsAsync(ct);
        var curEntries = await db.ListOperatingEntriesAsync(startDay, endDay, null, null, ct);
        var prevEntries = await db.ListOperatingEntriesAsync(prevStart, prevEnd, null, null, ct);

        var curEff = orders.Where(o => IsEffective(o.Status) && o.PaymentTime.ToLocalTime().Date >= startDay && o.PaymentTime.ToLocalTime().Date <= endDay).ToList();
        var prevEff = orders.Where(o => IsEffective(o.Status) && o.PaymentTime.ToLocalTime().Date >= prevStart && o.PaymentTime.ToLocalTime().Date <= prevEnd).ToList();
        var curEffNos = curEff.Select(o => o.OrderNo).ToHashSet(StringComparer.Ordinal);
        var missingCostCount = items.Count(i => curEffNos.Contains(i.OrderNo) && (i.Quantity - i.ReturnQuantity) > 0m && i.PurchasePrice <= 0m);

        var curSales = PosMath.RoundHalfUp(curEff.Sum(o => o.FinalSalesAmount));
        var curCost = PosMath.RoundHalfUp(curEff.Sum(o => o.CostAmount));
        var curGross = PosMath.RoundHalfUp(curSales - curCost);
        var curOtherIn = PosMath.RoundHalfUp(curEntries.Where(x => x.Direction == OperatingCategory.DirectionIncome).Sum(x => x.Amount));
        var curExp = PosMath.RoundHalfUp(curEntries.Where(x => x.Direction == OperatingCategory.DirectionExpense).Sum(x => x.Amount));
        var curInvLoss = ComputeInventoryNetLoss(stockLogs, startDay, endDay);
        var curOpProfit = PosMath.RoundHalfUp(curGross + curOtherIn - curExp - curInvLoss);
        var curOpMargin = curSales > 0m ? PosMath.RoundHalfUp(curOpProfit / curSales * 100m, 2) : 0m;

        var prevSales = PosMath.RoundHalfUp(prevEff.Sum(o => o.FinalSalesAmount));
        var prevCost = PosMath.RoundHalfUp(prevEff.Sum(o => o.CostAmount));
        var prevGross = PosMath.RoundHalfUp(prevSales - prevCost);
        var prevOtherIn = PosMath.RoundHalfUp(prevEntries.Where(x => x.Direction == OperatingCategory.DirectionIncome).Sum(x => x.Amount));
        var prevExp = PosMath.RoundHalfUp(prevEntries.Where(x => x.Direction == OperatingCategory.DirectionExpense).Sum(x => x.Amount));
        var prevInvLoss = ComputeInventoryNetLoss(stockLogs, prevStart, prevEnd);
        var prevOpProfit = PosMath.RoundHalfUp(prevGross + prevOtherIn - prevExp - prevInvLoss);

        decimal? mom = prevOpProfit != 0m
            ? PosMath.RoundHalfUp((curOpProfit - prevOpProfit) / Math.Abs(prevOpProfit) * 100m, 2)
            : null;

        var incomeRows = BuildOperatingCategoryRows(curEntries, prevEntries, OperatingCategory.DirectionIncome, curOtherIn);
        var expenseRows = BuildOperatingCategoryRows(curEntries, prevEntries, OperatingCategory.DirectionExpense, curExp);
        var hasExpense = curEntries.Any(x => x.Direction == OperatingCategory.DirectionExpense);

        return new OperatingProfitReportDto(
            startDay, endDay, prevStart, prevEnd,
            curSales, curCost, curGross, curOtherIn, curExp, curInvLoss, curOpProfit, curOpMargin,
            prevSales, prevCost, prevGross, prevOtherIn, prevExp, prevInvLoss, prevOpProfit,
            mom, incomeRows, expenseRows, hasExpense, missingCostCount);
    }

    // ==================== 内部辅助 ====================

    private sealed record ApportionedOrderItem(
        long GoodsId,
        string GoodsName,
        string GoodsBarcode,
        long? BrandId,
        long? CategoryId,
        decimal NetQty,
        decimal PurchasePrice,
        decimal NetSales,
        decimal Cost);

    /// <summary>
    /// FM-01 核心勾稽引擎：将有效订单的 FinalSalesAmount 按明细实际净成交额比例分摊到单品，
    /// 保证「全部商品净收入之和 === 订单销售净收入之和」且「商品毛利之和 === 订单总毛利」。
    /// </summary>
    private static List<ApportionedOrderItem> ApportionEffectiveOrderItems(
        List<SalesOrder> orders,
        List<SalesOrderItem> items,
        DateTime startDay,
        DateTime endDay)
    {
        var effectiveOrders = orders
            .Where(o => IsEffective(o.Status))
            .Where(o => { var d = o.PaymentTime.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .ToDictionary(o => o.OrderNo, StringComparer.Ordinal);

        var result = new List<ApportionedOrderItem>();
        foreach (var group in items.Where(i => effectiveOrders.ContainsKey(i.OrderNo)).GroupBy(i => i.OrderNo, StringComparer.Ordinal))
        {
            var order = effectiveOrders[group.Key];
            var netLines = group
                .Select(i =>
                {
                    var netQty = Math.Max(0m, i.Quantity - i.ReturnQuantity);
                    // DEF-033: GoodsPrice 已是扣券后的会员实付单价，分摊权重禁止再减 unitCoupon
                    var rawNet = Math.Max(0m, PosMath.RoundHalfUp(i.GoodsPrice * netQty));
                    var cost = PosMath.RoundHalfUp(i.PurchasePrice * netQty);
                    return (Item: i, NetQty: netQty, RawNet: rawNet, Cost: cost);
                })
                .Where(x => x.NetQty > 0m)
                .ToList();

            if (netLines.Count == 0) continue;

            var sumRaw = netLines.Sum(x => x.RawNet);
            var targetSales = order.FinalSalesAmount;
            var allocated = new decimal[netLines.Count];

            if (sumRaw > 0m)
            {
                decimal running = 0m;
                var maxIdx = 0;
                for (var idx = 0; idx < netLines.Count; idx++)
                {
                    if (netLines[idx].RawNet > netLines[maxIdx].RawNet) maxIdx = idx;
                    allocated[idx] = PosMath.RoundHalfUp(targetSales * (netLines[idx].RawNet / sumRaw));
                    running += allocated[idx];
                }
                allocated[maxIdx] = PosMath.RoundHalfUp(allocated[maxIdx] + (targetSales - running));
            }
            else
            {
                var share = PosMath.RoundHalfUp(targetSales / netLines.Count);
                decimal running = 0m;
                for (var idx = 0; idx < netLines.Count; idx++)
                {
                    allocated[idx] = share;
                    running += share;
                }
                allocated[0] = PosMath.RoundHalfUp(allocated[0] + (targetSales - running));
            }

            for (var idx = 0; idx < netLines.Count; idx++)
            {
                var line = netLines[idx];
                result.Add(new ApportionedOrderItem(
                    line.Item.GoodsId,
                    line.Item.GoodsName,
                    line.Item.GoodsBarcode,
                    line.Item.BrandId,
                    line.Item.CategoryId,
                    line.NetQty,
                    line.Item.PurchasePrice,
                    allocated[idx],
                    line.Cost));
            }
        }

        return result;
    }

    private static bool TryParseRefundLogAmount(string? description, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(description) || !description.TrimStart().StartsWith('{'))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(description);
            var root = doc.RootElement;
            if (!root.TryGetProperty("action", out var actEl)) return false;
            var act = actEl.GetString();
            if (!string.Equals(act, "FULL_REFUND", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(act, "PARTIAL_REFUND", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!root.TryGetProperty("refundAmount", out var amtEl)) return false;
            if (amtEl.ValueKind == JsonValueKind.Number && amtEl.TryGetDecimal(out var dec))
            {
                amount = PosMath.RoundHalfUp(dec);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static (decimal EndingBalance, bool IsHistorical) ComputeEndingMemberBalance(
        List<MemberProfile> members,
        List<MemberLog> logs,
        DateTime endDayLocal)
    {
        // STAB-19: 合并会员会将来源会员置 Deleted 并写 -X 与目标会员 +X 两条 MERGE 日志；
        // 必须统计全量会员（含已合并清零账号）余额与全量余额流水，才能让合并净变动抵消为 0、历史总余额准确无漂移。
        var currentTotal = PosMath.RoundHalfUp(members.Sum(m => m.Balance));
        if (endDayLocal.Date >= DateTime.Today)
        {
            return (currentTotal, false);
        }

        var deltaAfterEnd = logs
            .Where(l => string.Equals(l.Type, "BALANCE", StringComparison.OrdinalIgnoreCase))
            .Where(l => l.CreateTime.ToLocalTime().Date > endDayLocal.Date)
            .Sum(l => l.Amount);

        var historical = PosMath.RoundHalfUp(Math.Max(0m, currentTotal - deltaAfterEnd));
        return (historical, true);
    }

    private static decimal ComputeInventoryNetLoss(List<StockLog> stockLogs, DateTime startDay, DateTime endDay)
    {
        var relevant = stockLogs
            .Where(x => { var d = x.CreatedAtUtc.ToLocalTime().Date; return d >= startDay && d <= endDay; })
            .Where(x => IsCode(x.Type, InventoryDoc.TypeOutbound) || IsCode(x.Type, "SCRAP") || IsCode(x.Type, InventoryDoc.TypeCheck))
            .ToList();

        // ImpactAmount 为负表示盘亏/报损，为正表示盘盈；净损失 = -Sum(ImpactAmount)（若无 ImpactAmount 则用 -Quantity * CostPriceSnapshot）
        decimal netImpact = 0m;
        foreach (var log in relevant)
        {
            var impact = log.ImpactAmount != 0m
                ? log.ImpactAmount
                : PosMath.RoundHalfUp(log.Quantity * log.CostPriceSnapshot);
            netImpact += impact;
        }
        return PosMath.RoundHalfUp(-netImpact);
    }

    private static decimal ComputeExternalRefund(List<SalesOrder> rangeOrders, List<SalesOrderPay> rangePays)
    {
        var paysByOrder = rangePays.GroupBy(p => p.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        decimal total = 0m;
        foreach (var ord in rangeOrders)
        {
            var ordRefund = ord.Status is SalesOrder.StatusRefunded or SalesOrder.StatusReturn
                ? ord.PayAmount
                : Math.Max(0m, ord.PayAmount - ord.FinalSalesAmount);
            if (ordRefund <= 0m) continue;
            if (!paysByOrder.TryGetValue(ord.OrderNo, out var oPays) || oPays.Count == 0) continue;
            var extAmt = oPays.Where(p => !IsCode(p.PayMethodCode, "BALANCE")).Sum(p => p.NetAmount);
            var totAmt = oPays.Sum(p => p.NetAmount);
            if (extAmt > 0m && totAmt > 0m)
            {
                total += PosMath.RoundHalfUp(ordRefund * (extAmt / totAmt));
            }
        }
        return PosMath.RoundHalfUp(total);
    }

    private static Dictionary<string, decimal> ComputeExternalRefundByChannel(
        List<SalesOrder> rangeOrders,
        List<SalesOrderPay> rangePays,
        IReadOnlyDictionary<string, string> payTagMap)
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var paysByOrder = rangePays.GroupBy(p => p.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var ord in rangeOrders)
        {
            var ordRefund = ord.Status is SalesOrder.StatusRefunded or SalesOrder.StatusReturn
                ? ord.PayAmount
                : Math.Max(0m, ord.PayAmount - ord.FinalSalesAmount);
            if (ordRefund <= 0m) continue;
            if (!paysByOrder.TryGetValue(ord.OrderNo, out var oPays) || oPays.Count == 0) continue;
            var totAmt = oPays.Sum(p => p.NetAmount);
            if (totAmt <= 0m) continue;
            foreach (var p in oPays.Where(x => !IsCode(x.PayMethodCode, "BALANCE")))
            {
                var key = ResolveChannelKeyAndName(p, payTagMap).Code;
                var part = PosMath.RoundHalfUp(ordRefund * (p.NetAmount / totAmt));
                map[key] = PosMath.RoundHalfUp(map.GetValueOrDefault(key) + part);
            }
        }
        return map;
    }

    private static (DateTime PrevStart, DateTime PrevEnd) ResolvePreviousPeriod(DateTime startDay, DateTime endDay)
    {
        // 若恰好是整月，则上期为上一个自然月
        if (startDay.Day == 1 && endDay.Day == DateTime.DaysInMonth(endDay.Year, endDay.Month) && startDay.Year == endDay.Year && startDay.Month == endDay.Month)
        {
            var ps = startDay.AddMonths(-1);
            return (ps, new DateTime(ps.Year, ps.Month, DateTime.DaysInMonth(ps.Year, ps.Month)));
        }
        var spanDays = (int)(endDay - startDay).TotalDays + 1;
        return (startDay.AddDays(-spanDays), startDay.AddDays(-1));
    }

    private static List<OperatingProfitCategoryRowDto> BuildOperatingCategoryRows(
        List<OperatingEntry> curEntries,
        List<OperatingEntry> prevEntries,
        string direction,
        decimal curTotal)
    {
        // STAB-07: 按 CategoryId 单键聚合（取同组最新一条记录的分类名称），避免分类改名后 ToDictionary 报重复键崩溃
        var curMap = curEntries.Where(x => x.Direction == direction)
            .GroupBy(x => x.CategoryId)
            .ToDictionary(
                g => g.Key,
                g => (CategoryName: g.OrderByDescending(e => e.CreatedAtUtc).First().CategoryName,
                      Amount: PosMath.RoundHalfUp(g.Sum(x => x.Amount))));
        var prevMap = prevEntries.Where(x => x.Direction == direction)
            .GroupBy(x => x.CategoryId)
            .ToDictionary(
                g => g.Key,
                g => (CategoryName: g.OrderByDescending(e => e.CreatedAtUtc).First().CategoryName,
                      Amount: PosMath.RoundHalfUp(g.Sum(x => x.Amount))));

        var allIds = curMap.Keys.Union(prevMap.Keys).Distinct();
        return allIds.Select(id =>
        {
            var name = curMap.TryGetValue(id, out var c) ? c.CategoryName : prevMap[id].CategoryName;
            var curAmt = curMap.TryGetValue(id, out var c2) ? c2.Amount : 0m;
            var prevAmt = prevMap.TryGetValue(id, out var p2) ? p2.Amount : 0m;
            var share = curTotal > 0m ? PosMath.RoundHalfUp(curAmt / curTotal * 100m, 1) : 0m;
            return new OperatingProfitCategoryRowDto(id, name, curAmt, prevAmt, share);
        })
        .OrderByDescending(x => x.CurrentAmount)
        .ThenByDescending(x => x.PreviousAmount)
        .ToList();
    }

    private static async Task<Dictionary<string, string>> LoadPayTagMapAsync(IPersistenceSession db, CancellationToken ct)
    {
        var details = await db.ListSysDictDetailsAsync("paySubTag", ct);
        return details
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .GroupBy(x => x.Value.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => string.IsNullOrWhiteSpace(g.First().CnDesc) ? g.Key : g.First().CnDesc,
                StringComparer.OrdinalIgnoreCase);
    }

    private static (string Code, string Name) ResolveChannelKeyAndName(SalesOrderPay p, IReadOnlyDictionary<string, string> payTagMap)
    {
        if (IsCode(p.PayMethodCode, "CASH")) return ("CASH", "现金收银");
        if (IsCode(p.PayMethodCode, "BALANCE")) return ("BALANCE", "会员余额");
        var tag = string.IsNullOrWhiteSpace(p.PayTag) ? "AGGREGATE" : p.PayTag.Trim().ToUpperInvariant();
        var name = payTagMap.TryGetValue(tag, out var mapped) ? mapped : ResolvePayTagName(tag);
        return (tag, name);
    }

    private static List<PayChannelItemDto> BuildPayChannelBreakdownWithMap(
        List<SalesOrderPay> pays,
        decimal rechargeCash,
        decimal equityPackageCash,
        IReadOnlyDictionary<string, string> payTagMap)
    {
        var grouped = pays
            .GroupBy(p => ResolveChannelKeyAndName(p, payTagMap))
            .Select(g => (g.Key.Code, g.Key.Name, Amount: PosMath.RoundHalfUp(g.Sum(x => x.NetAmount)), Count: g.Count()))
            .ToList();

        if (rechargeCash > 0m) grouped.Add(("RECHARGE", "会员储值充值", PosMath.RoundHalfUp(rechargeCash), 1));
        if (equityPackageCash > 0m) grouped.Add(("EQUITY_PKG", "品牌权益包售卖", PosMath.RoundHalfUp(equityPackageCash), 1));

        var total = grouped.Sum(x => x.Amount);
        return grouped
            .Where(x => x.Amount > 0m)
            .OrderByDescending(x => x.Amount)
            .Select(x => new PayChannelItemDto(x.Code, x.Name, x.Amount, total > 0m ? PosMath.RoundHalfUp(x.Amount / total * 100m, 1) : 0m, x.Count))
            .ToList();
    }

    private static List<DailyFinancePointDto> BuildRangeMonthlyPoints(DateTime startDay, DateTime endDay, List<SalesOrder> orders, List<RechargeOrder> recharges)
    {
        var result = new List<DailyFinancePointDto>();
        var cursor = new DateTime(startDay.Year, startDay.Month, 1);
        var limit = new DateTime(endDay.Year, endDay.Month, 1);
        while (cursor <= limit)
        {
            var eff = orders.Where(o => IsEffective(o.Status) && o.PaymentTime.ToLocalTime().Year == cursor.Year && o.PaymentTime.ToLocalTime().Month == cursor.Month).ToList();
            var net = PosMath.RoundHalfUp(eff.Sum(o => o.FinalSalesAmount));
            var cost = PosMath.RoundHalfUp(eff.Sum(o => o.CostAmount));
            var rec = PosMath.RoundHalfUp(recharges.Where(r => r.Status == RechargeOrder.StatusPaid && r.Amount > 0m && r.CreateTime.ToLocalTime().Year == cursor.Year && r.CreateTime.ToLocalTime().Month == cursor.Month).Sum(r => r.RealAmount));
            result.Add(new DailyFinancePointDto(cursor.ToString("yy-MM"), net, PosMath.RoundHalfUp(net - cost), rec, 0m, eff.Count));
            cursor = cursor.AddMonths(1);
        }
        return result;
    }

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
            var scanPay = PosMath.RoundHalfUp(dayPays.Where(p => IsCode(p.PayMethodCode, "AGGREGATE")).Sum(p => p.NetAmount));
            var cashPay = PosMath.RoundHalfUp(dayPays.Where(p => IsCode(p.PayMethodCode, "CASH")).Sum(p => p.NetAmount));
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
            .Select(g => (Code: g.Key.Item1, Name: g.Key.Item2, Amount: PosMath.RoundHalfUp(g.Sum(x => x.NetAmount)), Count: g.Count()))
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
        "YEARLY" => day.ToString("yyyy"),
        "MONTHLY" => day.ToString("yyyy-MM"),
        "WEEKLY" => $"{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):D2}",
        _ => day.ToString("yyyy-MM-dd")
    };

    private static int ToIsoDayOfWeek(DayOfWeek dow) => dow == DayOfWeek.Sunday ? 7 : (int)dow;
    private static bool IsEffective(string? s) => (s ?? "").Trim().ToUpperInvariant() is SalesOrder.StatusPaid or SalesOrder.StatusPartialRefunded;
    private static bool IsCode(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private sealed record StoredFinancePayment(string? PayMethodCode, decimal Amount);

    /// <summary>DEF-030: 从金额权益包 PaymentsJson 中剔除内部 BALANCE 支付，仅计外部资金流入。</summary>
    private static decimal ExtractExternalAmountRightPay(MemberAmountRight right)
    {
        if (string.IsNullOrWhiteSpace(right.PaymentsJson))
        {
            return PosMath.RoundHalfUp(right.PayAmount);
        }

        try
        {
            var pays = JsonSerializer.Deserialize<List<StoredFinancePayment>>(right.PaymentsJson);
            if (pays is { Count: > 0 })
            {
                return PosMath.RoundHalfUp(pays
                    .Where(p => !IsCode(p.PayMethodCode, "BALANCE") && p.Amount > 0m)
                    .Sum(p => p.Amount));
            }
        }
        catch { /* ignore malformed json */ }

        return PosMath.RoundHalfUp(right.PayAmount);
    }

    private static DateTime ResolveRefundTimeLocal(SalesOrder order)
        => (order.UpdateTime ?? order.PaymentTime).ToLocalTime();

    private static string ExtractBasePickupNo(string pickupNo)
    {
        var dash = pickupNo.LastIndexOf('-');
        return dash > 0 && int.TryParse(pickupNo[(dash + 1)..], out _) ? pickupNo[..dash] : pickupNo;
    }

    /// <summary>DEF-035: 按提货批次号分组汇总外部补差收款（优先读取批次首个 PaymentsJson 避免多品提货重复统计，剔除内部 BALANCE）。</summary>
    private static (decimal Cash, decimal Scan) ExtractExternalMakeupPay(IReadOnlyList<MemberAmountPickup> pickups)
    {
        decimal cash = 0m;
        decimal scan = 0m;
        foreach (var group in pickups.GroupBy(p => ExtractBasePickupNo(p.PickupNo), StringComparer.OrdinalIgnoreCase))
        {
            var batchJson = group.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.PaymentsJson))?.PaymentsJson;
            if (!string.IsNullOrWhiteSpace(batchJson))
            {
                try
                {
                    var pays = JsonSerializer.Deserialize<List<StoredFinancePayment>>(batchJson);
                    if (pays is { Count: > 0 })
                    {
                        foreach (var item in pays.Where(x => x.Amount > 0m && !IsCode(x.PayMethodCode, "BALANCE")))
                        {
                            if (IsCode(item.PayMethodCode, "CASH")) cash += item.Amount;
                            else scan += item.Amount;
                        }
                        continue;
                    }
                }
                catch { /* ignore malformed json */ }
            }

            foreach (var p in group)
            {
                if (p.MakeupPayAmount > 0m && !IsCode(p.MakeupPayMethod, "BALANCE"))
                {
                    if (IsCode(p.MakeupPayMethod, "CASH")) cash += p.MakeupPayAmount;
                    else scan += p.MakeupPayAmount;
                }
            }
        }

        return (PosMath.RoundHalfUp(cash), PosMath.RoundHalfUp(scan));
    }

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
