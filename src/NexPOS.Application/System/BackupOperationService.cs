using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 热备、归档校验与灾难恢复业务入口：在 Application 层统一校验权限，避免仅靠界面按钮隐藏。
/// </summary>
public sealed class BackupOperationService
{
    private readonly IBackupService _backupService;
    private readonly ILegacyMigrationService? _legacyMigrationService;
    private readonly CurrentUserSession _currentUser;

    public BackupOperationService(
        IBackupService backupService,
        CurrentUserSession currentUser,
        ILegacyMigrationService? legacyMigrationService = null)
    {
        _backupService = backupService;
        _legacyMigrationService = legacyMigrationService;
        _currentUser = currentUser;
    }

    public string BackupDirectoryPath
    {
        get
        {
            _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
            return _backupService.BackupDirectoryPath;
        }
    }

    public string SetBackupDirectory(string? directoryPath)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.SetBackupDirectory(directoryPath);
    }

    public IReadOnlyList<BackupArchiveSummary> ListLocalBackups()
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.ListLocalBackups();
    }

    public Task<BackupCreateResult> CreateManualBackupAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.CreateBackupAsync(kind: "Manual", ct: ct);
    }

    public Task<BackupVerificationResult> VerifyBackupAsync(string zipPath, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.VerifyBackupAsync(zipPath, ct);
    }

    public Task<BackupRestoreResult> RestoreBackupAsync(string zipPath, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.RestoreBackupAsync(zipPath, ct);
    }

    public Task ExportBackupCopyAsync(string sourceZipPath, string destinationZipPath, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        if (string.IsNullOrWhiteSpace(sourceZipPath) || !File.Exists(sourceZipPath))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "源备份文件不存在。");
        }

        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "目标导出路径不能为空。");
        }

        var dir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.Copy(sourceZipPath, destinationZipPath, overwrite: true);
        return Task.CompletedTask;
    }

    public Task<LegacyMigrationReport> DryRunLegacyMigrationAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        if (_legacyMigrationService is null)
        {
            throw new BusinessException(BizErrorCode.UnknownError, "旧版备份迁移服务未注册。");
        }

        return _legacyMigrationService.DryRunAndReconcileAsync(legacyZipPath, progress, ct);
    }

    public Task<LegacyMigrationReport> MigrateLegacyBackupAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        if (_legacyMigrationService is null)
        {
            throw new BusinessException(BizErrorCode.UnknownError, "旧版备份迁移服务未注册。");
        }

        return _legacyMigrationService.MigrateAndSwitchAsync(legacyZipPath, progress, ct);
    }
}
