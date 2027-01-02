namespace NexPOS.Application.System;

public sealed record AuthenticatedUser(
    long Id,
    string Username,
    string DisplayName,
    bool IsAdmin,
    bool MustChangePassword,
    IReadOnlySet<string> Permissions);

public sealed record UserListItem(
    long Id,
    string Username,
    string DisplayName,
    bool Enabled,
    bool IsBuiltin,
    bool MustChangePassword,
    DateTime? LastLoginAtUtc,
    IReadOnlyList<string> RoleCodes);

public sealed record UserDetail(
    long Id,
    string Username,
    string DisplayName,
    bool Enabled,
    bool IsBuiltin,
    bool MustChangePassword,
    DateTime? LastLoginAtUtc,
    IReadOnlyList<long> RoleIds);

public sealed record CreateUserRequest(
    string Username,
    string DisplayName,
    string Password,
    IReadOnlyList<long> RoleIds);

public sealed record UpdateUserRequest(
    long UserId,
    string Username,
    string DisplayName,
    IReadOnlyList<long> RoleIds);

public sealed record RoleListItem(
    long Id,
    string RoleCode,
    string RoleName,
    string? Description,
    bool IsBuiltin,
    bool IsAdmin,
    bool Enabled,
    int PermissionCount);

public sealed record RolePermissionView(string PermissionCode, string DisplayName, bool IsGranted);

public sealed record StoreProfileView(
    long Id,
    string StoreCode,
    string StoreName,
    decimal CashFloatAmount,
    decimal DefaultLowStockThreshold,
    string? LogoPath,
    string? IconPath,
    string? Remark,
    string? ContactPhone,
    string? Address);

public sealed record PrintConfigView(
    string Header,
    string? Phone,
    string? Address,
    string? WelcomeText,
    string? FooterText,
    bool AutoPrint,
    bool OpenCashDrawer,
    int FeedLines = 4);

public sealed record BusinessStrategyView(
    bool LowStockAlertEnabled,
    string DailyBackupTime,
    int SnapshotRefreshMinutes,
    bool CloudSyncEnabled,
    decimal TrafficOrderThreshold = 1.0m,
    decimal TrafficValueThreshold = 50.0m,
    int TurnoverLeadTime = 3,
    int TurnoverTargetDays = 14,
    int DeadStockDays = 60,
    int WeeklyAnalysisDays = 180,
    int MonthlyAnalysisDays = 365);

public sealed record DisplayPaymentQrItem(
    string Name,
    string ImagePath,
    bool IsDefault);

/// <summary>客显配置（1:1 对齐旧版 SYSTEM_SETTING/customer_display 全部业务项 + P3 兼容项）。</summary>
public sealed record CustomerDisplayConfigView(
    string WelcomeText,
    string PromoThreshold,
    string PromoTemplate,
    string PaymentCodes,
    bool Enabled = true,
    int IntervalSeconds = 5,
    IReadOnlyList<string>? Library = null,
    IReadOnlyList<string>? Playlist = null,
    IReadOnlyList<DisplayPaymentQrItem>? PaymentQrCodes = null);

public sealed record UpdateCustomerDisplayConfigRequest(
    string WelcomeText,
    string PromoThreshold,
    string PromoTemplate,
    string PaymentCodes,
    bool? Enabled = null,
    int? IntervalSeconds = null,
    IReadOnlyList<string>? Library = null,
    IReadOnlyList<string>? Playlist = null,
    IReadOnlyList<DisplayPaymentQrItem>? PaymentQrCodes = null);

public sealed record BrandConfigView(long Id, string BrandCode, string BrandName, bool CouponEnabled);

public sealed record StoreSettingsView(
    StoreProfileView Store,
    PrintConfigView Print,
    BusinessStrategyView Strategy,
    IReadOnlyList<BrandConfigView> Brands);

public sealed record UpdateStoreInfoRequest(
    string StoreName,
    string? LogoPath,
    string? IconPath,
    string? Remark,
    string? ContactPhone,
    string? Address);

public sealed record UpdatePrintConfigRequest(
    string Header,
    string? Phone,
    string? Address,
    string? WelcomeText,
    string? FooterText,
    bool AutoPrint,
    bool OpenCashDrawer,
    int FeedLines = 4);

public sealed record UpdateBusinessStrategyRequest(
    bool LowStockAlertEnabled,
    string DailyBackupTime,
    int SnapshotRefreshMinutes,
    bool CloudSyncEnabled,
    decimal? TrafficOrderThreshold = null,
    decimal? TrafficValueThreshold = null,
    int? TurnoverLeadTime = null,
    int? TurnoverTargetDays = null,
    int? DeadStockDays = null,
    int? WeeklyAnalysisDays = null,
    int? MonthlyAnalysisDays = null);

public sealed record UpsertBrandConfigRequest(string BrandCode, string BrandName, bool CouponEnabled);
