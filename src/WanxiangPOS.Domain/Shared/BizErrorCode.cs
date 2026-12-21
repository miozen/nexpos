namespace WanxiangPOS.Domain.Shared;

/// <summary>
/// 万象收银系统统一业务错误码。
/// </summary>
public enum BizErrorCode
{
    UnknownError = 1000,
    ValidationFailed = 1001,
    ConcurrencyConflict = 1002,
    DuplicateRequest = 1003,
    StateConflict = 1004,
    InsufficientStock = 2001,
    InsufficientBalance = 2002,
    // P3 收银交易（对应旧版 BizErrorStatus 20004~20011）
    PaymentNotEnough = 2004,
    ManualDiscountExceed = 2007,
    RefundNotFound = 2008,
    RefundRepeat = 2009,
    RefundQtyInvalid = 2010,
    RefundStatusInvalid = 2011,
    CouponNotEnough = 4003,
    DuplicateBarcode = 2101,
    DuplicateBrand = 2102,
    DuplicateCategory = 2103,
    CategoryHasChildren = 2104,
    CategoryInUse = 2105,
    BrandInUse = 2106,
    GoodInUse = 2107,
    DuplicateLevelPrice = 2108,
    InvalidCombo = 2109,
    MemberNotFound = 2201,
    MemberDeleteGuard = 2202,
    MemberMergeConflict = 2203,
    AuthenticationFailed = 3001,
    UserDisabled = 3002,
    Forbidden = 3003,
    DuplicateUser = 3004,
    AdminProtected = 3005,
    PasswordPolicyViolation = 3006,
    PasswordChangeRequired = 3007,
    LegacyPasswordResetRequired = 3008,
    DatabaseInitFailed = 9001,
    MigrationFailed = 9002,
    BackupVerificationFailed = 9003,
    BackupRestoreFailed = 9004
}

public static class BizErrorCodeExtensions
{
    public static string ToCodeString(this BizErrorCode errorCode) => errorCode switch
    {
        BizErrorCode.ValidationFailed => "POS_VALIDATION_FAILED",
        BizErrorCode.ConcurrencyConflict => "POS_CONCURRENCY_CONFLICT",
        BizErrorCode.DuplicateRequest => "POS_DUPLICATE_REQUEST",
        BizErrorCode.StateConflict => "POS_STATE_CONFLICT",
        BizErrorCode.InsufficientStock => "POS_INSUFFICIENT_STOCK",
        BizErrorCode.InsufficientBalance => "POS_INSUFFICIENT_BALANCE",
        BizErrorCode.PaymentNotEnough => "POS_PAYMENT_NOT_ENOUGH",
        BizErrorCode.ManualDiscountExceed => "POS_MANUAL_DISCOUNT_EXCEED",
        BizErrorCode.RefundNotFound => "POS_REFUND_NOT_FOUND",
        BizErrorCode.RefundRepeat => "POS_REFUND_REPEAT",
        BizErrorCode.RefundQtyInvalid => "POS_REFUND_QTY_INVALID",
        BizErrorCode.RefundStatusInvalid => "POS_REFUND_STATUS_INVALID",
        BizErrorCode.CouponNotEnough => "COUPON_NOT_ENOUGH",
        BizErrorCode.DuplicateBarcode => "GMS_DUPLICATE_BARCODE",
        BizErrorCode.DuplicateBrand => "GMS_DUPLICATE_BRAND",
        BizErrorCode.DuplicateCategory => "GMS_DUPLICATE_CATEGORY",
        BizErrorCode.CategoryHasChildren => "GMS_CATEGORY_HAS_CHILDREN",
        BizErrorCode.CategoryInUse => "GMS_CATEGORY_IN_USE",
        BizErrorCode.BrandInUse => "GMS_BRAND_IN_USE",
        BizErrorCode.GoodInUse => "GMS_GOOD_IN_USE",
        BizErrorCode.DuplicateLevelPrice => "GMS_DUPLICATE_LEVEL_PRICE",
        BizErrorCode.InvalidCombo => "GMS_INVALID_COMBO",
        BizErrorCode.MemberNotFound => "UMS_MEMBER_NOT_FOUND",
        BizErrorCode.MemberDeleteGuard => "UMS_MEMBER_DELETE_GUARD",
        BizErrorCode.MemberMergeConflict => "UMS_MEMBER_MERGE_CONFLICT",
        BizErrorCode.AuthenticationFailed => "AUTH_INVALID_CREDENTIALS",
        BizErrorCode.UserDisabled => "AUTH_USER_DISABLED",
        BizErrorCode.Forbidden => "AUTH_FORBIDDEN",
        BizErrorCode.DuplicateUser => "AUTH_DUPLICATE_USER",
        BizErrorCode.AdminProtected => "AUTH_ADMIN_PROTECTED",
        BizErrorCode.PasswordPolicyViolation => "AUTH_PASSWORD_POLICY",
        BizErrorCode.PasswordChangeRequired => "AUTH_PASSWORD_CHANGE_REQUIRED",
        BizErrorCode.LegacyPasswordResetRequired => "AUTH_LEGACY_PASSWORD_RESET_REQUIRED",
        BizErrorCode.DatabaseInitFailed => "SYS_DATABASE_INIT_FAILED",
        BizErrorCode.MigrationFailed => "SYS_MIGRATION_FAILED",
        BizErrorCode.BackupVerificationFailed => "SYS_BACKUP_VERIFICATION_FAILED",
        BizErrorCode.BackupRestoreFailed => "SYS_BACKUP_RESTORE_FAILED",
        _ => "POS_UNKNOWN_ERROR"
    };
}
