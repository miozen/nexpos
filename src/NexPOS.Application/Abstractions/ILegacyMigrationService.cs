namespace NexPOS.Application.Abstractions;

/// <summary>
/// R4.1 旧版 MoneyPOS 真实备份兼容迁移（方案 A）与零误差对账契约。
/// </summary>
public interface ILegacyMigrationService
{
    /// <summary>
    /// 干跑试算与零误差对账：仅在独立临时目录解析、转换并对账，绝不触碰当前数据库与 assets。
    /// </summary>
    Task<LegacyMigrationReport> DryRunAndReconcileAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// 正式迁移并切换：先干跑通过零误差门禁，再创建 PreRestore 安全热备点，分阶段替换当前数据库与 assets。
    /// </summary>
    Task<LegacyMigrationReport> MigrateAndSwitchAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}

public sealed record LegacyTableReconciliation(
    string SourceTable,
    string TargetTable,
    string Category,
    long SourceRowCount,
    long TargetRowCount,
    bool RowCountMatched,
    string Note);

public sealed record LegacyMetricReconciliation(
    string MetricName,
    decimal SourceValue,
    decimal TargetValue,
    decimal Diff,
    bool Matched);

public sealed record LegacyMigrationReport(
    bool Succeeded,
    bool SwitchedToLive,
    string SourceZipPath,
    string SourceAppVersion,
    string SourceBackupTime,
    string SourceSchemaVersion,
    bool ManifestFound,
    IReadOnlyList<string> DetectedTenantIds,
    int AssetsSourceCount,
    int AssetsTargetCount,
    long AssetsSourceBytes,
    long AssetsTargetBytes,
    bool CloudSyncDisabledForSafety,
    int LegacyBcryptUserCount,
    IReadOnlyList<LegacyTableReconciliation> Tables,
    IReadOnlyList<LegacyMetricReconciliation> Metrics,
    IReadOnlyList<string> Warnings,
    string? PreRestoreZipPath,
    long ElapsedMs,
    string SummaryText);
