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

/// <summary>商品毛利排行、毛利快照审计、财务总览、资金流水、商品利润与经营利润报表子服务。</summary>
internal sealed class ProfitAndFundFlowService(
    IPersistenceSessionFactory sessionFactory,
    CurrentUserSession? currentUser)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly CurrentUserSession? _currentUser = currentUser;

    // ==================== 4. 商品毛利排行（FM-01 修正：统一使用实际成交价与整单优惠分摊口径） ====================

    public async Task<List<ProfitRankingItemDto>> GetProfitRankingAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
        var report = await GetProductProfitReportAsync(startDateLocal, endDateLocal, page: 1, pageSize: 50, ct: ct);
        return report.Top50Ranking
            .Select((x, idx) => new ProfitRankingItemDto(idx + 1, x.GoodsId, x.GoodsName, x.GoodsBarcode, x.NetQuantity, x.NetSales, x.Cost, x.Profit, x.MarginPercent))
            .ToList();
    }

    // ==================== 5. 毛利快照审计（FM-01 修正：吊牌价=SalePrice，实际成交价=GoodsPrice） ====================

    public async Task<GrossMarginAuditPageDto> GetGrossMarginAuditAsync(string? keyword, bool anomalyOnly, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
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


    // ==================== 12. 财务总览（FM-03：区间销售利润 + 资金流动 + 会员资产分离展示） ====================

    public async Task<FinanceOverviewDto> GetFinanceOverviewAsync(DateTime startDateLocal, DateTime endDateLocal, CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser);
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
        EnsureFinancePermission(_currentUser);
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
        EnsureFinancePermission(_currentUser);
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
        EnsureFinancePermission(_currentUser);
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

}