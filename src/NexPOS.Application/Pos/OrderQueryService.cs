using System.Text;
using System.Text.Json;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Pos;
using NexPOS.Domain.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.Pos;

/// <summary>销售订单查询用例（oms:order:list）。</summary>
public sealed class OrderQueryService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly CurrentUserSession _currentUser;

    public OrderQueryService(IPersistenceSessionFactory sessionFactory, CurrentUserSession currentUser)
    {
        _sessionFactory = sessionFactory;
        _currentUser = currentUser;
    }

    /// <summary>订单列表（按支付时间倒序）。</summary>
    public Task<List<OrderHeaderView>> ListOrdersAsync(int take = 200, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.OrderList);
        var size = Math.Clamp(take, 1, 1000);
        return ReadAsync(async session =>
        {
            var orders = await session.ListSalesOrdersAsync(ct);
            return orders
                .OrderByDescending(x => x.PaymentTime)
                .Take(size)
                .Select(x => new OrderHeaderView(
                    x.Id, x.OrderNo, x.MemberName, x.Status, x.FinalSalesAmount,
                    x.PayAmount, x.PaymentTime, x.RefundReason, x.CostAmount))
                .ToList();
        }, ct);
    }

    /// <summary>订单全局审计详情（头 + 会员多品牌身份 + 资金瀑布流 + 商品物理快照 + 支付构成 + 防篡改操作审计日志）。</summary>
    public Task<OrderDetailView?> GetDetailAsync(string orderNo, CancellationToken ct = default)
    {
        var allowed = _currentUser.HasPermission(PermissionCatalog.OrderList) ||
                      _currentUser.HasPermission(PermissionCatalog.PosCashier) ||
                      _currentUser.HasPermission(PermissionCatalog.MemberView);
        if (!allowed)
        {
            throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有查看订单详情的权限。");
        }
        return ReadAsync(async session =>
        {
            var order = await session.FindSalesOrderByNoAsync(orderNo, ct);
            if (order is null)
            {
                return null;
            }

            var lines = await session.ListSalesOrderItemsByNoAsync(orderNo, ct);
            var pays = await session.ListSalesOrderPaysByNoAsync(orderNo, ct);
            var logs = await session.ListOrderLogsByOrderIdAsync(order.Id, ct);
            var paySubTagDetails = await session.ListSysDictDetailsAsync("paySubTag", ct);
            var payTagMap = paySubTagDetails
                .Where(x => !string.IsNullOrWhiteSpace(x.Value))
                .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => string.IsNullOrWhiteSpace(g.First().CnDesc) ? g.Key : g.First().CnDesc,
                    StringComparer.OrdinalIgnoreCase);

            var member = order.MemberId > 0 ? await session.FindMemberByIdAsync(order.MemberId, ct) : null;
            var brandLevelBadges = new List<OrderBrandLevelBadgeView>();
            if (order.MemberId > 0)
            {
                var memberBrandLevels = await session.ListMemberBrandLevelsByMemberAsync(order.MemberId, ct);
                if (memberBrandLevels.Count > 0)
                {
                    var brands = (await session.ListProductBrandsAsync(ct))
                        .ToDictionary(x => x.Id.ToString(), x => x.Name, StringComparer.OrdinalIgnoreCase);
                    var levels = (await session.ListMemberLevelsAsync(ct))
                        .GroupBy(x => x.LevelCode, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);

                    foreach (var bl in memberBrandLevels)
                    {
                        var brandName = brands.TryGetValue(bl.Brand, out var bn) ? bn : bl.Brand;
                        var levelName = levels.TryGetValue(bl.LevelCode, out var ln) ? ln : bl.LevelCode;
                        brandLevelBadges.Add(new OrderBrandLevelBadgeView(brandName, levelName));
                    }
                }
            }

            var balanceAmount = PosMath.RoundHalfUp(pays
                .Where(x => string.Equals(x.PayMethodCode, PaymentMethod.Balance, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.NetAmount));
            var scanAmount = PosMath.RoundHalfUp(pays
                .Where(x => string.Equals(x.PayMethodCode, PaymentMethod.Aggregate, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.NetAmount));
            var cashAmount = PosMath.RoundHalfUp(pays
                .Where(x => string.Equals(x.PayMethodCode, PaymentMethod.Cash, StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.NetAmount));

            var scanTagLabels = pays
                .Where(x => string.Equals(x.PayMethodCode, PaymentMethod.Aggregate, StringComparison.OrdinalIgnoreCase) && x.NetAmount > 0m)
                .Select(x => ResolvePayTagLabel(x.PayTag, payTagMap, fallbackEmpty: "其他扫码"))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var refundAmount = PosMath.RoundHalfUp(Math.Max(0m, order.PayAmount - order.FinalSalesAmount));
            var displayTotalAmount = order.TotalAmount > 0m ? order.TotalAmount : order.RetailAmount;

            return new OrderDetailView(
                new OrderHeaderView(
                    order.Id, order.OrderNo, member?.Name ?? order.MemberName, order.Status, order.FinalSalesAmount,
                    order.PayAmount, order.PaymentTime, order.RefundReason, order.CostAmount,
                    order.CreateBy, displayTotalAmount, order.ActualCouponDeduct, order.WaivedCouponAmount,
                    order.UseVoucherAmount, order.ManualDiscountAmount, refundAmount, member?.Phone, order.MemberId,
                    order.Remark, balanceAmount, scanAmount, cashAmount),
                lines.Select(x => new OrderDetailLineView(
                    x.Id, x.GoodsName, x.GoodsBarcode, x.GoodsPrice, x.Quantity, x.ReturnQuantity, x.Coupon,
                    x.SalePrice, x.PurchasePrice)).ToList(),
                pays.Select(x => new PaymentView(
                    x.PayMethodCode, x.PayMethodName, x.PayTag, x.OriginalAmount, x.NetAmount, x.ChangeAllocated,
                    ResolvePayTagLabel(x.PayTag, payTagMap, fallbackEmpty: "—"))).ToList(),
                brandLevelBadges,
                scanTagLabels,
                logs.Select(x => new OrderAuditLogView(
                    x.Id, x.Description, FormatOrderLogDescription(x.Description, payTagMap), x.CreateBy, x.CreateTime)).ToList());
        }, ct);
    }

    private static string ResolvePayTagLabel(string? tagCode, IReadOnlyDictionary<string, string> payTagMap, string fallbackEmpty)
    {
        if (string.IsNullOrWhiteSpace(tagCode))
        {
            return fallbackEmpty;
        }

        var trimmed = tagCode.Trim();
        return payTagMap.TryGetValue(trimmed, out var label) ? label : trimmed;
    }

    private static string FormatOrderLogDescription(string? description, IReadOnlyDictionary<string, string> payTagMap)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return "—";
        }

        var trimmed = description.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            return trimmed;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return trimmed;
            }

            var sb = new StringBuilder();
            var action = root.TryGetProperty("action", out var actionProp) ? actionProp.GetString() : null;
            if (string.Equals(action, "SETTLE_SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("收银结算成功");
            }
            else if (string.Equals(action, "FULL_REFUND", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("整单全额退款");
            }
            else if (string.Equals(action, "PARTIAL_REFUND", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("部分商品退货");
            }

            if (root.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.String)
            {
                var itemsText = itemsProp.GetString();
                if (!string.IsNullOrWhiteSpace(itemsText))
                {
                    sb.AppendLine($"[退货明细]：{itemsText}");
                }
            }

            if (root.TryGetProperty("refundAmount", out var refundAmtProp))
            {
                sb.AppendLine($"[退款金额]：¥{FormatJsonMoney(refundAmtProp)}");
            }

            if (root.TryGetProperty("reason", out var reasonProp) && reasonProp.ValueKind == JsonValueKind.String)
            {
                var reasonText = reasonProp.GetString();
                if (!string.IsNullOrWhiteSpace(reasonText))
                {
                    sb.AppendLine($"[退款原因]：{reasonText}");
                }
            }

            if (root.TryGetProperty("payMethods", out var payMethodsProp) && payMethodsProp.ValueKind == JsonValueKind.String)
            {
                var rawMethods = payMethodsProp.GetString();
                if (!string.IsNullOrWhiteSpace(rawMethods))
                {
                    var translated = string.Join(" + ", rawMethods.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(m =>
                        {
                            if (string.Equals(m, "CASH", StringComparison.OrdinalIgnoreCase)) return "现金";
                            if (string.Equals(m, "BALANCE", StringComparison.OrdinalIgnoreCase)) return "会员余额";
                            if (m.StartsWith("AGGREGATE:", StringComparison.OrdinalIgnoreCase))
                            {
                                var tag = m["AGGREGATE:".Length..];
                                return $"扫码({ResolvePayTagLabel(tag, payTagMap, "其他扫码")})";
                            }
                            if (string.Equals(m, "AGGREGATE", StringComparison.OrdinalIgnoreCase)) return "聚合扫码";
                            return m;
                        }));
                    sb.AppendLine($"[支付组合]：{translated}");
                }
            }

            if (root.TryGetProperty("finalPay", out var finalPayProp))
            {
                sb.AppendLine($"[应付金额]：¥{FormatJsonMoney(finalPayProp)}");
            }

            if (root.TryGetProperty("totalPaid", out var totalPaidProp))
            {
                sb.AppendLine($"[实付金额]：¥{FormatJsonMoney(totalPaidProp)}");
            }

            if (root.TryGetProperty("change", out var changeProp))
            {
                sb.AppendLine($"[找零金额]：¥{FormatJsonMoney(changeProp)}");
            }

            var formatted = sb.ToString().TrimEnd();
            return string.IsNullOrWhiteSpace(formatted) ? trimmed : formatted;
        }
        catch
        {
            return trimmed;
        }
    }

    private static string FormatJsonMoney(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var dec))
        {
            return dec.ToString("0.00", global::System.Globalization.CultureInfo.InvariantCulture);
        }

        if (el.ValueKind == JsonValueKind.String &&
            decimal.TryParse(el.GetString(), global::System.Globalization.NumberStyles.Any, global::System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed.ToString("0.00", global::System.Globalization.CultureInfo.InvariantCulture);
        }

        return el.ToString();
    }

    /// <summary>
    /// 构建小票票面数据（结算后自动打印与订单重打共用，重打由调用方决定 openDrawer=false）。
    /// 权限：pos.cashier / oms.order.list / oms.order.return 任一即可（收银台与订单管理入口）。
    /// </summary>
    public Task<ReceiptModelDto?> BuildReceiptAsync(string orderNo, CancellationToken ct = default)
    {
        var allowed = _currentUser.HasPermission(PermissionCatalog.PosCashier) ||
                      _currentUser.HasPermission(PermissionCatalog.OrderList) ||
                      _currentUser.HasPermission(PermissionCatalog.OrderReturn);
        if (!allowed)
        {
            throw new BusinessException(BizErrorCode.Forbidden, "当前账号没有打印小票的权限。");
        }

        return ReadAsync(async session =>
        {
            var order = await session.FindSalesOrderByNoAsync(orderNo, ct);
            if (order is null)
            {
                return null;
            }

            var print = await session.GetPrintConfigAsync(ct) ?? PrintConfig.CreateDefault(DateTime.UtcNow);
            var lines = await session.ListSalesOrderItemsByNoAsync(orderNo, ct);
            var pays = await session.ListSalesOrderPaysByNoAsync(orderNo, ct);
            var member = order.MemberId > 0 ? await session.FindMemberByIdAsync(order.MemberId, ct) : null;
            var voucherCount = order.UseVoucherAmount > 0m ? 1 : 0;

            return new ReceiptModelDto(
                print.Header,
                print.Phone,
                print.Address,
                print.WelcomeText,
                print.FooterText,
                print.AutoPrint,
                print.OpenCashDrawer,
                order.OrderNo,
                order.PaymentTime,
                lines.Select(x => new ReceiptLineDto(
                    x.GoodsName, x.Quantity, x.GoodsPrice, PosMath.RoundHalfUp(x.GoodsPrice * x.Quantity), x.SalePrice)).ToList(),
                order.RetailAmount,
                order.PrivilegeAmount,
                order.ManualDiscountAmount,
                order.ActualCouponDeduct,
                order.UseVoucherAmount,
                order.FinalSalesAmount,
                pays.Select(x => new ReceiptPaymentDto(x.PayMethodName, x.OriginalAmount, x.ChangeAllocated)).ToList(),
                pays.Sum(x => x.ChangeAllocated),
                member?.Name ?? (order.MemberId > 0 ? order.MemberName : null),
                member?.Balance,
                member?.Coupon,
                voucherCount,
                print.FeedLines);
        }, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
