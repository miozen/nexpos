using System.Globalization;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

public sealed record CloudBackupConfigView(
    bool Enabled,
    string Protocol,
    string Endpoint,
    string BucketName,
    string KeyPrefix,
    string AccessKeyId,
    bool SecretAccessKeyConfigured,
    bool EncryptionPassphraseConfigured,
    int RetentionCount,
    bool ConfigurationComplete,
    DateTime? LastSuccessAtUtc,
    string? LastUploadedFileName,
    string? LastError);

public sealed record CloudBackupSecretsView(
    string SecretAccessKey,
    string EncryptionPassphrase);

public sealed record SaveCloudBackupConfigRequest(
    bool Enabled,
    string? Protocol,
    string? Endpoint,
    string? BucketName,
    string? KeyPrefix,
    string? AccessKeyId,
    string? SecretAccessKey,
    string? EncryptionPassphrase,
    int RetentionCount);

public sealed record CloudBackupUploadResult(
    string LocalArchivePath,
    string RemoteObjectKey,
    string RemoteFileName,
    long EncryptedSizeBytes,
    int PrunedRemoteCount);

/// <summary>
/// Cloudflare R2 / S3 兼容加密全库云备份应用服务（D-046 方案 A）：
/// 复用本地热备 ZIP，经 AES-256-GCM 端到端加密后上传至云端，支持自动轮转、下载解密与一键安全恢复。
/// </summary>
public sealed class CloudBackupService : IDisposable
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly IBackupService _backupService;
    private readonly BackupOperationService _backupOperations;
    private readonly ICloudBackupStorageClient _storageClient;
    private readonly WanxiangStorageOptions _storageOptions;
    private readonly CurrentUserSession _currentUser;
    private readonly Func<DateTime> _utcNow;

    private readonly SemaphoreSlim _runLock = new(1, 1);
    private DateTime _lastAutoAttemptUtc = DateTime.MinValue;
    private DateTime _lastScheduledLocalDate = DateTime.MinValue;
    private string? _lastScheduledLocalZipPath;

    public void Dispose() => _runLock.Dispose();

    public CloudBackupService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        IBackupService backupService,
        BackupOperationService backupOperations,
        ICloudBackupStorageClient storageClient,
        WanxiangStorageOptions storageOptions,
        CurrentUserSession currentUser,
        Func<DateTime>? utcNow = null)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _backupService = backupService;
        _backupOperations = backupOperations;
        _storageClient = storageClient;
        _storageOptions = storageOptions;
        _currentUser = currentUser;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public async Task<CloudBackupConfigView> GetConfigAsync(CancellationToken ct = default)
    {
        RequireViewOrManagePermission();
        await using var session = await _sessionFactory.CreateSessionAsync(ct).ConfigureAwait(false);
        var config = await session.FindCloudBackupConfigAsync(ct).ConfigureAwait(false)
                     ?? CloudBackupConfig.CreateDefault(_utcNow());
        return ToView(config);
    }

    public async Task<CloudBackupSecretsView> RevealSecretsAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        await using var session = await _sessionFactory.CreateSessionAsync(ct).ConfigureAwait(false);
        var config = await session.FindCloudBackupConfigAsync(ct).ConfigureAwait(false)
                     ?? CloudBackupConfig.CreateDefault(_utcNow());
        return new CloudBackupSecretsView(config.SecretAccessKey, config.EncryptionPassphrase);
    }

    public async Task<CloudBackupConfigView> SaveConfigAsync(SaveCloudBackupConfigRequest request, CancellationToken ct = default)
    {
        RequireManagePermission();
        ArgumentNullException.ThrowIfNull(request);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token).ConfigureAwait(false);
            var now = _utcNow();
            var config = await session.FindCloudBackupConfigAsync(token).ConfigureAwait(false);
            if (config is null)
            {
                config = CloudBackupConfig.CreateDefault(now);
                await session.AddCloudBackupConfigAsync(config, token).ConfigureAwait(false);
            }

            config.Update(
                enabled: request.Enabled,
                protocol: request.Protocol,
                endpoint: request.Endpoint,
                bucketName: request.BucketName,
                keyPrefix: request.KeyPrefix,
                accessKeyId: request.AccessKeyId,
                secretAccessKey: request.SecretAccessKey,
                encryptionPassphrase: request.EncryptionPassphrase,
                retentionCount: request.RetentionCount,
                utcNow: now);

            if (config.Enabled && !config.HasCompleteConfiguration())
            {
                throw new BusinessException(
                    BizErrorCode.ValidationFailed,
                    string.Equals(config.Protocol, CloudBackupConfig.ProtocolWebDav, StringComparison.OrdinalIgnoreCase)
                        ? "启用自动云备份前，请完整填写服务地址、用户名、密码和备份加密口令。"
                        : "启用自动云备份前，请完整填写服务地址、存储桶、Access Key、Secret Key 和备份加密口令。");
            }

            await session.SaveChangesAsync(token).ConfigureAwait(false);
            return ToView(config);
        }, ct).ConfigureAwait(false);
    }

    public async Task TestConnectionAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: false, ct).ConfigureAwait(false);
        await _storageClient.TestConnectionAsync(ToConnection(config), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CloudBackupRemoteObject>> ListRemoteBackupsAsync(CancellationToken ct = default)
    {
        RequireViewOrManagePermission();
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: false, ct).ConfigureAwait(false);
        return await _storageClient.ListObjectsAsync(ToConnection(config), config.KeyPrefix, ct).ConfigureAwait(false);
    }

    public async Task<CloudBackupUploadResult> CreateAndUploadBackupAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: true, ct).ConfigureAwait(false);
        var local = await _backupOperations.CreateManualBackupAsync(ct).ConfigureAwait(false);
        return await EncryptAndUploadCoreAsync(config, local.ArchivePath, ct).ConfigureAwait(false);
    }

    public async Task<CloudBackupUploadResult> UploadExistingLocalBackupAsync(string localZipPath, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        if (string.IsNullOrWhiteSpace(localZipPath) || !File.Exists(localZipPath))
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "指定的本地备份文件不存在。");
        }

        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: true, ct).ConfigureAwait(false);
        return await EncryptAndUploadCoreAsync(config, localZipPath, ct).ConfigureAwait(false);
    }

    public async Task<string> DownloadAndDecryptBackupAsync(string objectKey, string destinationZipPath, CancellationToken ct = default)
    {
        RequireViewOrManagePermission();
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: true, ct).ConfigureAwait(false);
        var tempEnc = Path.Combine(_storageOptions.StagingDirectory, $"cloud_dl_{Guid.NewGuid():N}.zip.enc");
        var tempZip = Path.Combine(_storageOptions.StagingDirectory, $"cloud_dec_{Guid.NewGuid():N}.zip");
        try
        {
            Directory.CreateDirectory(_storageOptions.StagingDirectory);
            await _storageClient.DownloadFileAsync(ToConnection(config), objectKey, tempEnc, ct).ConfigureAwait(false);
            await BackupArchiveCrypto.DecryptFileAsync(tempEnc, tempZip, config.EncryptionPassphrase, ct).ConfigureAwait(false);

            var verify = await _backupService.VerifyBackupAsync(tempZip, ct).ConfigureAwait(false);
            if (!verify.IsValid)
            {
                throw new BusinessException(BizErrorCode.BackupVerificationFailed, $"解密后归档校验失败：{verify.FailureReason}");
            }

            var destDir = Path.GetDirectoryName(destinationZipPath);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            File.Copy(tempZip, destinationZipPath, overwrite: true);
            return destinationZipPath;
        }
        finally
        {
            TryDeleteFile(tempEnc);
            TryDeleteFile(tempZip);
        }
    }

    public async Task<BackupRestoreResult> RestoreFromRemoteBackupAsync(string objectKey, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: true, ct).ConfigureAwait(false);
        var tempEnc = Path.Combine(_storageOptions.StagingDirectory, $"cloud_restore_{Guid.NewGuid():N}.zip.enc");
        var tempZip = Path.Combine(_storageOptions.StagingDirectory, $"cloud_restore_{Guid.NewGuid():N}.zip");
        try
        {
            Directory.CreateDirectory(_storageOptions.StagingDirectory);
            await _storageClient.DownloadFileAsync(ToConnection(config), objectKey, tempEnc, ct).ConfigureAwait(false);
            await BackupArchiveCrypto.DecryptFileAsync(tempEnc, tempZip, config.EncryptionPassphrase, ct).ConfigureAwait(false);

            var verify = await _backupService.VerifyBackupAsync(tempZip, ct).ConfigureAwait(false);
            if (!verify.IsValid)
            {
                throw new BusinessException(BizErrorCode.BackupVerificationFailed, $"云备份完整性校验失败：{verify.FailureReason}");
            }

            return await _backupService.RestoreBackupAsync(tempZip, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFile(tempEnc);
            TryDeleteFile(tempZip);
        }
    }

    public async Task DeleteRemoteBackupAsync(string objectKey, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        var config = await LoadRequiredConnectionConfigAsync(requirePassphrase: false, ct).ConfigureAwait(false);
        await _storageClient.DeleteObjectAsync(ToConnection(config), objectKey, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 后台定时心跳调用：达到经营策略的每日自动热备时刻且当日尚未成功上传时，静默热备并加密上传至云端。
    /// </summary>
    public async Task<bool> TryRunScheduledBackupAsync(CancellationToken ct = default)
    {
        if (!await _runLock.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            var nowUtc = _utcNow();
            if ((nowUtc - _lastAutoAttemptUtc).TotalMinutes < 30)
            {
                return false;
            }

            CloudBackupConfig? config;
            string dailyBackupTime;
            await using (var session = await _sessionFactory.CreateSessionAsync(ct).ConfigureAwait(false))
            {
                config = await session.FindCloudBackupConfigAsync(ct).ConfigureAwait(false);
                var strategy = await session.GetBusinessStrategyAsync(ct).ConfigureAwait(false);
                dailyBackupTime = strategy?.DailyBackupTime ?? "03:00";
            }

            if (config is null || !config.Enabled || !config.HasCompleteConfiguration())
            {
                return false;
            }

            var nowLocal = nowUtc.ToLocalTime();
            if (!TimeSpan.TryParseExact(dailyBackupTime, @"hh\:mm", CultureInfo.InvariantCulture, out var targetTime))
            {
                targetTime = new TimeSpan(3, 0, 0);
            }

            if (nowLocal.TimeOfDay < targetTime)
            {
                return false;
            }

            if (config.LastSuccessAtUtc.HasValue && config.LastSuccessAtUtc.Value.ToLocalTime().Date >= nowLocal.Date)
            {
                return false;
            }

            _lastAutoAttemptUtc = nowUtc;
            // A-08: 当日若已创建本地定时热备包（例如前次上传因断网失败），重试时复用该本地包避免重复落盘撑爆磁盘
            string localArchivePath;
            if (_lastScheduledLocalDate == nowLocal.Date &&
                !string.IsNullOrWhiteSpace(_lastScheduledLocalZipPath) &&
                File.Exists(_lastScheduledLocalZipPath))
            {
                localArchivePath = _lastScheduledLocalZipPath;
            }
            else
            {
                var local = await _backupService.CreateBackupAsync(kind: "Daily", ct: ct).ConfigureAwait(false);
                localArchivePath = local.ArchivePath;
                _lastScheduledLocalDate = nowLocal.Date;
                _lastScheduledLocalZipPath = localArchivePath;
            }

            await EncryptAndUploadCoreAsync(config, localArchivePath, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _runLock.Release();
        }
    }

    private async Task<CloudBackupUploadResult> EncryptAndUploadCoreAsync(
        CloudBackupConfig config,
        string localZipPath,
        CancellationToken ct)
    {
        var fileName = Path.GetFileName(localZipPath);
        var encFileName = fileName + ".enc";
        var objectKey = $"{CloudBackupConfig.NormalizePrefix(config.KeyPrefix)}/{encFileName}";
        var tempEnc = Path.Combine(_storageOptions.StagingDirectory, $"cloud_up_{Guid.NewGuid():N}.zip.enc");

        try
        {
            Directory.CreateDirectory(_storageOptions.StagingDirectory);
            await BackupArchiveCrypto.EncryptFileAsync(localZipPath, tempEnc, config.EncryptionPassphrase, ct).ConfigureAwait(false);
            var encLength = new FileInfo(tempEnc).Length;

            var conn = ToConnection(config);
            await _storageClient.UploadFileAsync(conn, objectKey, tempEnc, ct).ConfigureAwait(false);

            var pruned = 0;
            try
            {
                var remoteList = await _storageClient.ListObjectsAsync(conn, config.KeyPrefix, ct).ConfigureAwait(false);
                var ordered = remoteList
                    .OrderByDescending(x => x.LastModifiedUtc)
                    .ThenByDescending(x => x.ObjectKey, StringComparer.Ordinal)
                    .ToList();
                if (ordered.Count > config.RetentionCount)
                {
                    foreach (var obsolete in ordered.Skip(config.RetentionCount))
                    {
                        await _storageClient.DeleteObjectAsync(conn, obsolete.ObjectKey, ct).ConfigureAwait(false);
                        pruned++;
                    }
                }
            }
            catch
            {
                // 清理超期旧包失败不影响本次上传成功状态
            }

            await RecordOutcomeAsync(success: true, encFileName, error: null, CancellationToken.None).ConfigureAwait(false);
            return new CloudBackupUploadResult(localZipPath, objectKey, encFileName, encLength, pruned);
        }
        catch (Exception ex)
        {
            try
            {
                await RecordOutcomeAsync(success: false, uploadedFileName: null, error: ex.Message, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }
            throw;
        }
        finally
        {
            TryDeleteFile(tempEnc);
        }
    }

    private async Task RecordOutcomeAsync(bool success, string? uploadedFileName, string? error, CancellationToken ct)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token).ConfigureAwait(false);
            var now = _utcNow();
            var config = await session.FindCloudBackupConfigAsync(token).ConfigureAwait(false);
            if (config is null)
            {
                config = CloudBackupConfig.CreateDefault(now);
                await session.AddCloudBackupConfigAsync(config, token).ConfigureAwait(false);
            }

            if (success && !string.IsNullOrWhiteSpace(uploadedFileName))
            {
                config.RecordSuccess(uploadedFileName, now);
            }
            else if (!string.IsNullOrWhiteSpace(error))
            {
                config.RecordFailure(error, now);
            }

            await session.SaveChangesAsync(token).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    private async Task<CloudBackupConfig> LoadRequiredConnectionConfigAsync(bool requirePassphrase, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct).ConfigureAwait(false);
        var config = await session.FindCloudBackupConfigAsync(ct).ConfigureAwait(false);
        if (config is null || !config.HasCompleteConnection())
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请先保存完整的云端存储地址、存储桶和访问密钥。");
        }

        if (requirePassphrase && string.IsNullOrWhiteSpace(config.EncryptionPassphrase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请先设置并保存备份加密口令后再执行云端加密传输。");
        }

        return config;
    }

    private void RequireManagePermission()
        => _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);

    private void RequireViewOrManagePermission()
    {
        if (!_currentUser.IsAuthenticated)
        {
            _currentUser.EnsurePermission(PermissionCatalog.BackupCreate);
        }

        if (!_currentUser.HasPermission(PermissionCatalog.StoreEdit) &&
            !_currentUser.HasPermission(PermissionCatalog.BackupCreate))
        {
            throw new BusinessException(BizErrorCode.Forbidden, "当前账号无权查看或操作云端备份。");
        }
    }

    private static CloudBackupConnectionInfo ToConnection(CloudBackupConfig config)
        => new(config.Protocol, config.Endpoint, config.BucketName, config.KeyPrefix, config.AccessKeyId, config.SecretAccessKey);

    private static CloudBackupConfigView ToView(CloudBackupConfig config)
        => new(
            Enabled: config.Enabled,
            Protocol: config.Protocol,
            Endpoint: config.Endpoint,
            BucketName: config.BucketName,
            KeyPrefix: config.KeyPrefix,
            AccessKeyId: config.AccessKeyId,
            SecretAccessKeyConfigured: !string.IsNullOrWhiteSpace(config.SecretAccessKey),
            EncryptionPassphraseConfigured: !string.IsNullOrWhiteSpace(config.EncryptionPassphrase),
            RetentionCount: config.RetentionCount,
            ConfigurationComplete: config.HasCompleteConfiguration(),
            LastSuccessAtUtc: config.LastSuccessAtUtc,
            LastUploadedFileName: config.LastUploadedFileName,
            LastError: config.LastError);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }
}
