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

namespace NexPOS.Application.Finance.Analytics;

/// <summary>财务核算公共辅助：权限校验、FM-01 订单分摊勾稽、渠道汇总与周期计算。</summary>
internal static class FinanceAnalyticsShared
{
    internal static void EnsureFinancePermission(CurrentUserSession? currentUser, bool allowCashier = false)
    {
        if (currentUser is null)
        {
            return;
        }

        currentUser.EnsureAuthenticated();

        if (currentUser.Current!.IsAdmin ||
            currentUser.HasPermission(PermissionCatalog.OrderList) ||
            (allowCashier && currentUser.HasPermission(PermissionCatalog.PosCashier)))
        {
            return;
        }

        throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有查看财务报表的权限。");
    }

    internal sealed record ApportionedOrderItem(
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
    internal static List<ApportionedOrderItem> ApportionEffectiveOrderItems(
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

    internal static bool TryParseRefundLogAmount(string? description, out decimal amount)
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

    internal static (decimal EndingBalance, bool IsHistorical) ComputeEndingMemberBalance(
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

    internal static decimal ComputeInventoryNetLoss(List<StockLog> stockLogs, DateTime startDay, DateTime endDay)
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

    internal static decimal ComputeExternalRefund(List<SalesOrder> rangeOrders, List<SalesOrderPay> rangePays)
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

    internal static Dictionary<string, decimal> ComputeExternalRefundByChannel(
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

    internal static (DateTime PrevStart, DateTime PrevEnd) ResolvePreviousPeriod(DateTime startDay, DateTime endDay)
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

    internal static List<OperatingProfitCategoryRowDto> BuildOperatingCategoryRows(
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

    internal static async Task<Dictionary<string, string>> LoadPayTagMapAsync(IPersistenceSession db, CancellationToken ct)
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

    internal static (string Code, string Name) ResolveChannelKeyAndName(SalesOrderPay p, IReadOnlyDictionary<string, string> payTagMap)
    {
        if (IsCode(p.PayMethodCode, "CASH")) return ("CASH", "现金收银");
        if (IsCode(p.PayMethodCode, "BALANCE")) return ("BALANCE", "会员余额");
        var tag = string.IsNullOrWhiteSpace(p.PayTag) ? "AGGREGATE" : p.PayTag.Trim().ToUpperInvariant();
        var name = payTagMap.TryGetValue(tag, out var mapped) ? mapped : ResolvePayTagName(tag);
        return (tag, name);
    }

    internal static List<PayChannelItemDto> BuildPayChannelBreakdownWithMap(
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

    internal static List<DailyFinancePointDto> BuildRangeMonthlyPoints(DateTime startDay, DateTime endDay, List<SalesOrder> orders, List<RechargeOrder> recharges)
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

    internal static DashboardPeriodKpiDto BuildPeriodKpi(List<SalesOrder> current, List<SalesOrder>? baseline, decimal divisor)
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

    internal static decimal? CalcTrendPercent(decimal current, decimal baseline)
    {
        if (baseline <= 0m) return null;
        return PosMath.RoundHalfUp((current - baseline) / baseline * 100m, 1);
    }

    internal static List<DailyFinancePointDto> BuildDailyPoints(DateTime startDay, DateTime endDay, List<SalesOrder> orders, List<SalesOrderPay> pays, List<RechargeOrder> recharges)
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

    internal static List<DailyFinancePointDto> BuildMonthlyPoints(int year, List<SalesOrder> orders, List<RechargeOrder> recharges)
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

    internal static List<DailyFinancePointDto> BuildRecentMonthsPoints(DateTime today, int count, List<SalesOrder> orders, List<RechargeOrder> recharges)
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

    internal static List<PayChannelItemDto> BuildPayChannelBreakdown(List<SalesOrderPay> pays, decimal rechargeCash)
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

    internal static string FormatPeriodKey(DateTime day, string dim) => dim switch
    {
        "YEARLY" => day.ToString("yyyy"),
        "MONTHLY" => day.ToString("yyyy-MM"),
        "WEEKLY" => $"{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):D2}",
        _ => day.ToString("yyyy-MM-dd")
    };

    internal static int ToIsoDayOfWeek(DayOfWeek dow) => dow == DayOfWeek.Sunday ? 7 : (int)dow;
    internal static bool IsEffective(string? s) => (s ?? "").Trim().ToUpperInvariant() is SalesOrder.StatusPaid or SalesOrder.StatusPartialRefunded;
    internal static bool IsCode(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    internal sealed record StoredFinancePayment(string? PayMethodCode, decimal Amount);

    /// <summary>DEF-030: 从金额权益包 PaymentsJson 中剔除内部 BALANCE 支付，仅计外部资金流入。</summary>
    internal static decimal ExtractExternalAmountRightPay(MemberAmountRight right)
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

    internal static DateTime ResolveRefundTimeLocal(SalesOrder order)
        => (order.UpdateTime ?? order.PaymentTime).ToLocalTime();

    internal static string ExtractBasePickupNo(string pickupNo)
    {
        var dash = pickupNo.LastIndexOf('-');
        return dash > 0 && int.TryParse(pickupNo[(dash + 1)..], out _) ? pickupNo[..dash] : pickupNo;
    }

    /// <summary>DEF-035: 按提货批次号分组汇总外部补差收款（优先读取批次首个 PaymentsJson 避免多品提货重复统计，剔除内部 BALANCE）。</summary>
    internal static (decimal Cash, decimal Scan) ExtractExternalMakeupPay(IReadOnlyList<MemberAmountPickup> pickups)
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

    internal static string ResolvePayTagName(string tag) => tag.ToUpperInvariant() switch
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