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

    /// <summary>订单详情（头 + 明细 + 支付）。允许订单查询权限或前台收银员权限直查关联单据。</summary>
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
            var member = order.MemberId > 0 ? await session.FindMemberByIdAsync(order.MemberId, ct) : null;
            var refundAmount = PosMath.RoundHalfUp(Math.Max(0m, order.PayAmount - order.FinalSalesAmount));
            return new OrderDetailView(
                new OrderHeaderView(
                    order.Id, order.OrderNo, order.MemberName, order.Status, order.FinalSalesAmount,
                    order.PayAmount, order.PaymentTime, order.RefundReason, order.CostAmount,
                    order.CreateBy, order.TotalAmount, order.ActualCouponDeduct, order.WaivedCouponAmount,
                    order.UseVoucherAmount, order.ManualDiscountAmount, refundAmount, member?.Phone, order.MemberId),
                lines.Select(x => new OrderDetailLineView(
                    x.Id, x.GoodsName, x.GoodsBarcode, x.GoodsPrice, x.Quantity, x.ReturnQuantity, x.Coupon)).ToList(),
                pays.Select(x => new PaymentView(
                    x.PayMethodCode, x.PayMethodName, x.PayTag, x.OriginalAmount, x.NetAmount, x.ChangeAllocated)).ToList());
        }, ct);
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
                    x.GoodsName, x.Quantity, x.GoodsPrice, PosMath.RoundHalfUp(x.GoodsPrice * x.Quantity))).ToList(),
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
                voucherCount);
        }, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
