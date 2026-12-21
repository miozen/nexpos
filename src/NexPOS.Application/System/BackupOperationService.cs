using NexPOS.Application.Abstractions;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 热备业务入口：在 Application 层校验权限，避免仅靠界面按钮隐藏。
/// </summary>
public sealed class BackupOperationService
{
    private readonly IBackupService _backupService;
    private readonly CurrentUserSession _currentUser;

    public BackupOperationService(IBackupService backupService, CurrentUserSession currentUser)
    {
        _backupService = backupService;
        _currentUser = currentUser;
    }

    public Task<BackupCreateResult> CreateManualBackupAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        return _backupService.CreateBackupAsync(kind: "Manual", ct: ct);
    }
}
