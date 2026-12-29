using NexPOS.Domain.CloudSync;

namespace NexPOS.Application.CloudSync;

public sealed record MemberCloudSnapshot(
    long MemberId,
    string Status,
    long? MergedToMemberId,
    string? Code,
    string? Name,
    string? Phone,
    string? Type,
    decimal Balance,
    decimal CouponBalance,
    DateTime SourceUpdatedAtUtc,
    IReadOnlyDictionary<string, string> BrandLevels,
    IReadOnlyDictionary<string, string> BrandLevelDescriptions,
    IReadOnlyList<MemberCloudCouponWallet> UnusedCoupons,
    IReadOnlyList<MemberCloudQuantityRight> QuantityRights,
    IReadOnlyList<MemberCloudAmountRight> AmountRights,
    IReadOnlyList<MemberCloudTargetPlan> TargetPlans);

public sealed record MemberCloudCouponWallet(long RuleId, string? RuleName, long Count);

public sealed record MemberCloudQuantityRight(
    long RightId,
    string? BrandId,
    long GoodsId,
    string? GoodsName,
    int RemainingQuantity,
    string Status);

public sealed record MemberCloudAmountRight(
    long RightId,
    string? BrandId,
    string? TierCode,
    string? TierName,
    string? PricingLevelCode,
    decimal RemainingAmount,
    string Status);

public sealed record MemberCloudTargetPlan(
    long PlanId,
    string? BrandId,
    string? CurrentLevelCode,
    string? TargetTierCode,
    string? TargetTierName,
    string? TargetPricingLevelCode,
    decimal TargetAmount,
    decimal ProgressAmount,
    decimal RemainingAmount,
    string Status);

public sealed record MemberCloudSyncConfigView(
    string? Endpoint,
    string StoreId,
    bool Enabled,
    bool SigningSecretConfigured,
    bool SearchHmacSecretConfigured);

public sealed record SaveMemberCloudSyncConfigRequest(
    string? Endpoint,
    string? StoreId,
    string? SigningSecretBase64,
    string? SearchHmacSecretBase64,
    bool Enabled);

public sealed record MemberCloudSyncSecretReveal(
    string? SigningSecretBase64,
    string? SearchHmacSecretBase64);

public sealed record MemberCloudSyncStatusView(
    bool Enabled,
    bool ConfigurationComplete,
    string StoreId,
    long Pending,
    long Failed,
    long Processing,
    long Sent,
    string BootstrapStatus,
    long? BootstrapCursorMemberId,
    long? BootstrapTotalEnqueued,
    DateTime? BootstrapCompletedAtUtc,
    DateTime? LastSentAtUtc);

public sealed record MemberCloudSyncLogItemView(
    long MemberId,
    string MemberName,
    string PhoneMasked,
    string Operation,
    string OperationLabel,
    long SnapshotVersion,
    string VersionLabel,
    string Status,
    string StatusLabel,
    int RetryCount,
    string TimeText,
    string DetailText);

public sealed record MemberCloudSyncLogPageView(
    IReadOnlyList<MemberCloudSyncLogItemView> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record CloudSyncItem(CloudMemberSyncOutbox Outbox, MemberCloudSnapshot? Snapshot);

public sealed record CloudBatchRequest(string Body, IReadOnlyDictionary<string, string> Headers);

public interface ICloudMemberSyncPublisher
{
    Task PublishAsync(CloudMemberSyncConfig config, IReadOnlyList<CloudSyncItem> items, CancellationToken ct = default);
    Task TestConnectionAsync(CloudMemberSyncConfig config, CancellationToken ct = default);
}
