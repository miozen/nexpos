namespace NexPOS.Application.Members;

public sealed record MemberView(
    long Id,
    string Code,
    string Name,
    string Type,
    string Phone,
    string Province,
    string City,
    string District,
    string Address,
    decimal Balance,
    decimal Coupon,
    decimal ConsumeAmount,
    decimal ConsumeCoupon,
    int ConsumeTimes,
    int CancelTimes,
    string Remark,
    bool Deleted,
    DateTime? LastVisitTime,
    int VoucherCount,
    Dictionary<string, string> BrandLevels,
    Dictionary<string, string> BrandLevelDesc);

public sealed record MemberListResult(List<MemberView> Items, int Total, int Page, int Size);

public sealed record MemberQuery(
    string? Code,
    string? Name,
    string? Phone,
    string? Type,
    int Page = 1,
    int Size = 10,
    string? OrderBy = null,
    string? OrderDirection = null,
    string? Keyword = null);

public sealed record MemberUpsertRequest(
    long? Id,
    string Name,
    string Type,
    string Phone,
    string? Province,
    string? City,
    string? District,
    string? Address,
    decimal Coupon,
    string? Remark,
    Dictionary<string, string>? BrandLevels);

public sealed record MemberCatalogView(
    List<MemberBrandOptionView> Brands,
    List<MemberLevelOptionView> Levels);

public sealed record MemberBrandOptionView(string Id, string Name, IReadOnlyList<string>? OpenLevelCodes = null);

public sealed record MemberLevelOptionView(string Code, string DisplayName, bool Enabled);

public sealed record MemberImportRow(
    string Name,
    string Phone,
    decimal Balance,
    decimal Coupon,
    int VoucherCount,
    Dictionary<string, string> BrandLevels);

public sealed record MemberImportResult(int Inserted, int Updated, int Skipped, string Message);

public sealed record MemberExportView(
    List<string> Headers,
    List<List<object>> Rows,
    string SheetName,
    string FileName);

public sealed record MemberLogQuery(
    long? MemberId,
    string? Phone,
    string? Type,
    string? OperateType,
    int Page = 1,
    int Size = 20);

public sealed record MemberLogView(
    long Id,
    long MemberId,
    string? MemberName,
    string? MemberPhone,
    string Type,
    string OperateType,
    decimal Amount,
    decimal AfterAmount,
    string? Remark,
    string CreateBy,
    DateTime CreateTime,
    string? OrderNo,
    decimal? RealAmount);

public sealed record MemberLogResult(List<MemberLogView> Items, int Total, int Page, int Size);

public sealed record MemberRankView(long Id, string Name, string Phone, decimal Amount, int Times);

public sealed record MemberGoodsRankView(string GoodsName, int BuyCount);

public sealed record MemberConsumeOrderView(
    string OrderNo,
    DateTime PaymentTime,
    string Status,
    decimal TotalAmount,
    decimal PayAmount,
    decimal FinalSalesAmount,
    decimal ActualCouponDeduct,
    string? Remark);

public sealed record MemberMergePreviewView(
    MemberSummaryView Source,
    MemberSummaryView Target,
    int SourceOrderCount,
    int SourceUnusedCouponCount,
    bool SourceHasCouponCredit,
    List<string> Blockers,
    bool MergeAllowed);

public sealed record MemberSummaryView(long Id, string Name, string Phone, decimal Balance, decimal Coupon);

public sealed record MemberMergeCommand(
    string RequestNo,
    long SourceMemberId,
    long TargetMemberId,
    string Reason);
