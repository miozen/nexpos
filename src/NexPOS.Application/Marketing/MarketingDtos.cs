namespace NexPOS.Application.Marketing;

public sealed record CouponRuleSummaryDto(
    long Id,
    string Name,
    decimal ThresholdAmount,
    decimal DiscountAmount,
    int ValidDays,
    bool Enabled,
    int UnusedIssuedCount,
    int TotalIssuedCount,
    string? Remark,
    DateTime UpdateTime)
{
    public string ThresholdText => $"满 ¥{ThresholdAmount:0.##}";
    public string DiscountText => $"减 ¥{DiscountAmount:0.##}";
    public string StatusText => Enabled ? "启用" : "停用";
    public string DisplayText => $"{Name}（满¥{ThresholdAmount:0.##}减¥{DiscountAmount:0.##}）";
}

public sealed record SaveCouponRuleRequest(
    long? Id,
    string Name,
    decimal ThresholdAmount,
    decimal DiscountAmount,
    int ValidDays,
    bool Enabled,
    string? Remark);

public sealed record BatchIssueVoucherRequest(
    IReadOnlyList<long> MemberIds,
    long RuleId,
    int Quantity,
    string? Remark = null,
    string? OperatorName = null);

public sealed record BatchIssueVoucherResult(
    string BatchNo,
    int MemberCount,
    int TotalCouponsIssued);

/// <summary>1:1 对齐旧版 GET /pos/couponRule/memberCoupons/{memberId}。</summary>
public sealed record MemberAvailableCouponDto(
    long RuleId,
    string Name,
    decimal ThresholdAmount,
    decimal DiscountAmount,
    int OwnedCount);

public sealed record CategorySalesRankDto(
    int Rank,
    long CategoryId,
    string CategoryName,
    decimal SalesQty,
    decimal SalesAmount,
    decimal SharePercent);

public sealed record TopGoodsRankDto(
    int Rank,
    long GoodsId,
    string GoodsName,
    string GoodsBarcode,
    decimal SalesQty,
    decimal SalesAmount);

public sealed record MarketingBoardDto(
    DateTime StartDate,
    DateTime EndDate,
    decimal TotalNetSales,
    decimal TotalNetQty,
    int ActiveGoodsCount,
    int ActiveCategoryCount,
    IReadOnlyList<CategorySalesRankDto> Categories,
    IReadOnlyList<TopGoodsRankDto> TopGoods);

public sealed record GoodsTrendSeriesDto(
    long GoodsId,
    string GoodsName,
    IReadOnlyList<decimal> DailySalesAmounts,
    IReadOnlyList<decimal> DailySalesQuantities);

public sealed record GoodsTrendResultDto(
    IReadOnlyList<string> DateLabels,
    IReadOnlyList<GoodsTrendSeriesDto> Series);
