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

/// <summary>交接班默认时段、交班确认与对账单子服务。</summary>
internal sealed class ShiftHandoverService(
    IPersistenceSessionFactory sessionFactory,
    CurrentUserSession? currentUser,
    WanxiangStorageOptions? storage)
{
    private readonly IPersistenceSessionFactory _sessionFactory = sessionFactory;
    private readonly CurrentUserSession? _currentUser = currentUser;
    private readonly WanxiangStorageOptions? _storage = storage;

    // ==================== 3. 交接班对账单 ====================

    /// <summary>获取交接班默认起止时间：有上次交班记录则从上次交班起算，否则从首笔营业订单或今日 00:00 起算。</summary>
    public async Task<(DateTime StartLocal, DateTime EndLocal, DateTime? LastHandoverLocal, string? LastOperator)> GetShiftHandoverDefaultsAsync(CancellationToken ct = default)
    {
        EnsureFinancePermission(_currentUser, allowCashier: true);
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
        EnsureFinancePermission(_currentUser, allowCashier: true);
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
        EnsureFinancePermission(_currentUser, allowCashier: true);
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

}