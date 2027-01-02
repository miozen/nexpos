using NexPOS.Domain.Pos;

namespace NexPOS.Application.Pos;

/// <summary>购物车明细（收银台传入）。</summary>
public sealed record CartLineRequest(
    long GoodsId,
    string GoodsName,
    long? BrandId,
    string Barcode,
    decimal Quantity,
    decimal? MemberPrice,
    decimal? CouponAmount,
    bool IsDiscountParticipable,
    bool IsCombo,
    long? CategoryId,
    string? CategoryName);

/// <summary>支付输入（组合支付）。</summary>
public sealed record PaymentRequest(
    string PayMethodCode,
    string? PayTag,
    decimal Amount);

/// <summary>满减券规则输入（DEF-025：支持指定 RuleId 由服务端查库权威校验）。</summary>
public sealed record VoucherRuleRequest(decimal ThresholdAmount, decimal DiscountAmount, long? RuleId = null);

/// <summary>试算请求。</summary>
public sealed record TrialRequest(
    IReadOnlyList<CartLineRequest> Items,
    long? MemberId,
    int VoucherCount,
    VoucherRuleRequest? VoucherRule,
    decimal ManualDeduct,
    bool WaiveCoupon,
    IReadOnlyList<PaymentRequest>? Payments);

/// <summary>试算结果（SettleResultVO 等价，试算与结算共用）。</summary>
public sealed record TrialResult(
    decimal TotalRetailAmount,
    decimal TotalMemberAmount,
    decimal TotalPrivilegeAmount,
    decimal TotalCostAmount,
    decimal ActualCouponDeduct,
    decimal WaivedCouponAmount,
    decimal ParticipatingAmount,
    decimal VoucherDeduct,
    decimal ManualDeduct,
    decimal FinalPayAmount,
    decimal TotalPaid,
    decimal ChangeAmount,
    decimal NetReceived,
    IReadOnlyList<PaymentView> Payments,
    IReadOnlyList<LineView> Lines);

public sealed record PaymentView(
    string PayMethodCode,
    string PayMethodName,
    string? PayTag,
    decimal OriginalAmount,
    decimal NetAmount,
    decimal ChangeAllocated,
    string? PayTagLabel = null);

public sealed record LineView(
    long GoodsId,
    string GoodsName,
    decimal Quantity,
    decimal RetailPrice,
    decimal MemberPrice,
    decimal CouponAmount,
    decimal SubTotal,
    long? BrandId = null,
    decimal CostPrice = 0m);

/// <summary>正式结算请求。</summary>
public sealed record CheckoutRequest(
    string RequestNo,
    TrialRequest Trial,
    string? Remark,
    string? MemberName,
    IReadOnlyList<long>? SelectedTargetPlanIds = null);

/// <summary>结算结果。</summary>
public sealed record CheckoutResult(
    string OrderNo,
    string RequestNo,
    string Status,
    TrialResult Pricing,
    long OrderId,
    bool Replayed);

/// <summary>退款请求。</summary>
public sealed record RefundRequest(
    string OrderNo,
    string RequestNo,
    bool FullRefund,
    IReadOnlyList<RefundLineRequest>? Lines,
    string? RefundReason);

public sealed record RefundLineRequest(long DetailId, decimal ReturnQty);

/// <summary>退款结果。</summary>
public sealed record RefundResult(
    string OrderNo,
    string Status,
    decimal RefundAmount,
    string BizType,
    bool Replayed);

/// <summary>订单头查询视图。</summary>
public sealed record OrderHeaderView(
    long Id,
    string OrderNo,
    string MemberName,
    string Status,
    decimal FinalSalesAmount,
    decimal PayAmount,
    DateTime PaymentTime,
    string? RefundReason,
    decimal CostAmount = 0m,
    string? OperatorName = null,
    decimal TotalAmount = 0m,
    decimal ActualCouponDeduct = 0m,
    decimal WaivedCouponAmount = 0m,
    decimal UseVoucherAmount = 0m,
    decimal ManualDiscountAmount = 0m,
    decimal RefundAmount = 0m,
    string? MemberPhone = null,
    long MemberId = 0L,
    string? Remark = null,
    decimal BalanceAmount = 0m,
    decimal ScanAmount = 0m,
    decimal CashAmount = 0m);

/// <summary>订单明细查询视图。</summary>
public sealed record OrderDetailLineView(
    long Id,
    string GoodsName,
    string Barcode,
    decimal GoodsPrice,
    decimal Quantity,
    decimal ReturnQuantity,
    decimal Coupon,
    decimal SalePrice = 0m,
    decimal PurchasePrice = 0m);

/// <summary>订单关联会员品牌等级标签。</summary>
public sealed record OrderBrandLevelBadgeView(string BrandName, string LevelName);

/// <summary>订单防篡改操作审计日志视图。</summary>
public sealed record OrderAuditLogView(
    long Id,
    string Description,
    string FormattedDescription,
    string? CreateBy,
    DateTime CreateTime);

public sealed record OrderDetailView(
    OrderHeaderView Header,
    IReadOnlyList<OrderDetailLineView> Lines,
    IReadOnlyList<PaymentView> Payments,
    IReadOnlyList<OrderBrandLevelBadgeView>? MemberBrandLevels = null,
    IReadOnlyList<string>? ScanTagLabels = null,
    IReadOnlyList<OrderAuditLogView>? Logs = null);

/// <summary>小票明细行（Application 汇总，Desktop 编码为 ESC/POS）。</summary>
public sealed record ReceiptLineDto(string Name, decimal Quantity, decimal Price, decimal SubTotal, decimal? OriginalPrice = null);

/// <summary>小票支付行。</summary>
public sealed record ReceiptPaymentDto(string Name, decimal Amount, decimal ChangeAllocated);

/// <summary>
/// 小票票面数据（10 段结构对齐旧版 PosPrinterService.java:58-166）。
/// 由 Application 从订单/支付/打印配置汇总，Desktop 层 ReceiptBuilder 转为 GBK ESC/POS 字节。
/// </summary>
public sealed record ReceiptModelDto(
    string Header,
    string? Phone,
    string? Address,
    string? WelcomeText,
    string? FooterText,
    bool AutoPrint,
    bool OpenCashDrawer,
    string OrderNo,
    DateTime PaymentTime,
    IReadOnlyList<ReceiptLineDto> Lines,
    decimal RetailAmount,
    decimal PrivilegeAmount,
    decimal ManualDeduct,
    decimal CouponDeduct,
    decimal VoucherDeduct,
    decimal FinalPayAmount,
    IReadOnlyList<ReceiptPaymentDto> Payments,
    decimal ChangeAmount,
    string? MemberName = null,
    decimal? MemberBalance = null,
    decimal? MemberCouponBalance = null,
    int VoucherCount = 0,
    int FeedLines = 4);
