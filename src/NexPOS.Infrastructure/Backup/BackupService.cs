using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.Persistence;

namespace NexPOS.Infrastructure.Backup;

/// <summary>
/// 运行期在线热备与抗中断分阶段恢复服务：
/// 1) BackupDatabase (Pooling=False) + integrity_check + manifest SHA-256；
/// 2) 严格防护 Zip Slip 与 Zip Bomb；
/// 3) 恢复前先生成 PreRestore 回退点并写入 restore-state.json 标记，失败或重启中断时自动安全回退。
/// </summary>
public sealed class BackupService : IBackupService
{
    private const int CurrentFormatVersion = 1;
    private const string ExpectedAppName = "NexPOS";
    private const string LegacyAppName = "WanxiangPOS";
    private const long MaxExtractedTotalBytes = 2L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly WanxiangStorageOptions _storage;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly ILogger<BackupService> _logger;
    private readonly Action? _beforeAssetsSwapHook;
    private string? _customBackupDirectory;

    public BackupService(
        WanxiangStorageOptions storage,
        IWriteCoordinator writeCoordinator,
        ILogger<BackupService> logger)
        : this(storage, writeCoordinator, logger, beforeAssetsSwapHook: null)
    {
    }

    internal BackupService(
        WanxiangStorageOptions storage,
        IWriteCoordinator writeCoordinator,
        ILogger<BackupService> logger,
        Action? beforeAssetsSwapHook)
    {
        _storage = storage;
        _writeCoordinator = writeCoordinator;
        _logger = logger;
        _beforeAssetsSwapHook = beforeAssetsSwapHook;
        _customBackupDirectory = LoadCustomBackupDirectory();
    }

    public string DefaultBackupDirectoryPath => _storage.BackupDirectory;
    public string BackupDirectoryPath => string.IsNullOrWhiteSpace(_customBackupDirectory) ? _storage.BackupDirectory : _customBackupDirectory;
    public string AssetsDirectoryPath => _storage.AssetsDirectory;

    public string SetBackupDirectory(string? directoryPath)
    {
        var prefPath = Path.Combine(_storage.DataDirectory, "backup-dir.txt");
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            _customBackupDirectory = null;
            if (File.Exists(prefPath)) File.Delete(prefPath);
            Directory.CreateDirectory(_storage.BackupDirectory);
            return _storage.BackupDirectory;
        }

        var full = Path.GetFullPath(directoryPath.Trim());
        Directory.CreateDirectory(full);
        _customBackupDirectory = full;
        Directory.CreateDirectory(_storage.DataDirectory);
        var tmp = $"{prefPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, full);
            File.Move(tmp, prefPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmp);
        }
        return full;
    }

    private string? LoadCustomBackupDirectory()
    {
        try
        {
            var prefPath = Path.Combine(_storage.DataDirectory, "backup-dir.txt");
            if (File.Exists(prefPath))
            {
                var raw = File.ReadAllText(prefPath).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    return Path.GetFullPath(raw);
                }
            }
        }
        catch
        {
            // ignore corrupted preference file
        }

        return null;
    }

    public IReadOnlyList<BackupArchiveSummary> ListLocalBackups()
    {
        var files = new List<FileInfo>();
        var currentBackupDir = BackupDirectoryPath;
        if (Directory.Exists(currentBackupDir))
        {
            files.AddRange(new DirectoryInfo(currentBackupDir).EnumerateFiles("*.zip", SearchOption.TopDirectoryOnly));
        }

        if (Directory.Exists(_storage.PreRestoreDirectory) &&
            !string.Equals(_storage.PreRestoreDirectory, currentBackupDir, StringComparison.OrdinalIgnoreCase))
        {
            files.AddRange(new DirectoryInfo(_storage.PreRestoreDirectory).EnumerateFiles("*.zip", SearchOption.TopDirectoryOnly));
        }

        return files
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f =>
            {
                var kind = f.Name.Contains("PreRestore", StringComparison.OrdinalIgnoreCase)
                    ? "恢复前保护快照"
                    : f.Name.Contains("Startup", StringComparison.OrdinalIgnoreCase)
                        ? "启动自动热备"
                        : f.Name.Contains("Daily", StringComparison.OrdinalIgnoreCase)
                            ? "定时自动热备"
                            : "手动热备";
                return new BackupArchiveSummary(f.Name, f.FullName, kind, f.Length, f.LastWriteTime);
            })
            .ToList();
    }

    public Task<BackupCreateResult> CreateBackupAsync(
        string? destinationZipPath = null,
        string kind = "Manual",
        CancellationToken ct = default)
    {
        return _writeCoordinator.ExecuteWriteAsync(
            token => CreateBackupCoreAsync(destinationZipPath, kind, token),
            ct);
    }

    public async Task<BackupVerificationResult> VerifyBackupAsync(
        string zipPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            return new BackupVerificationResult(false, zipPath, null, "备份文件不存在。");
        }

        var verifyWorkDir = Path.Combine(_storage.StagingDirectory, $"verify_{Guid.NewGuid():N}");
        Directory.CreateDirectory(verifyWorkDir);

        try
        {
            var (manifest, failure) = await ExtractAndVerifyArchiveAsync(zipPath, verifyWorkDir, ct);
            if (failure is not null || manifest is null)
            {
                return new BackupVerificationResult(false, zipPath, manifest, failure ?? "备份清单无效。");
            }

            return new BackupVerificationResult(true, zipPath, manifest, null);
        }
        finally
        {
            TryDeleteDirectory(verifyWorkDir);
        }
    }

    public async Task<BackupRestoreResult> RestoreBackupAsync(
        string zipPath,
        CancellationToken ct = default)
    {
        _storage.EnsureDirectoriesExist();

        var verifyWorkDir = Path.Combine(_storage.StagingDirectory, $"restore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(verifyWorkDir);

        try
        {
            var (manifest, failure) = await ExtractAndVerifyArchiveAsync(zipPath, verifyWorkDir, ct);
            if (failure is not null || manifest is null)
            {
                return new BackupRestoreResult(false, zipPath, null, false, failure ?? "备份校验失败。");
            }

            return await _writeCoordinator.ExecuteWriteAsync(
                token => RestoreFromExtractedDirectoryAsync(zipPath, verifyWorkDir, token),
                ct);
        }
        finally
        {
            TryDeleteDirectory(verifyWorkDir);
        }
    }

    public async Task<bool> TryRecoverInterruptedRestoreAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_storage.RestoreStateMarkerPath))
        {
            return false;
        }

        RestoreStateMarker? marker;
        try
        {
            var json = await File.ReadAllTextAsync(_storage.RestoreStateMarkerPath, ct);
            marker = JsonSerializer.Deserialize<RestoreStateMarker>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            throw new BusinessException(
                BizErrorCode.BackupRestoreFailed,
                $"检测到恢复状态标记但无法解析，已阻止启动以防止数据不一致：{ex.Message}",
                ex);
        }

        if (marker is null || !string.Equals(marker.State, "InProgress", StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(_storage.RestoreStateMarkerPath);
            return false;
        }

        // STAB-05: 若恢复发生在全新无原库环境（PreRestoreBackupPath 为空），中断后不应永久锁死启动
        if (marker.PreRestoreBackupPath is null)
        {
            TryDeleteFile(_storage.RestoreStateMarkerPath);
            return false;
        }

        if (string.IsNullOrWhiteSpace(marker.PreRestoreBackupPath) || !File.Exists(marker.PreRestoreBackupPath))
        {
            throw new BusinessException(
                BizErrorCode.BackupRestoreFailed,
                $"检测到上次恢复在中断状态退出，但缺少 PreRestore 回退包：{marker.PreRestoreBackupPath}");
        }

        _logger.LogWarning("检测到未完成的恢复标记，开始从 {PreRestore} 自动回退...", marker.PreRestoreBackupPath);

        var recoverDir = Path.Combine(_storage.StagingDirectory, $"recover_{Guid.NewGuid():N}");
        Directory.CreateDirectory(recoverDir);
        try
        {
            var (manifest, failure) = await ExtractAndVerifyArchiveAsync(marker.PreRestoreBackupPath, recoverDir, ct);
            if (failure is not null || manifest is null)
            {
                throw new BusinessException(
                    BizErrorCode.BackupRestoreFailed,
                    $"自动回退失败，PreRestore 快照校验不通过：{failure}");
            }

            await SwapExtractedPayloadIntoLiveAsync(recoverDir, allowTestHook: false, ct);
            TryDeleteFile(_storage.RestoreStateMarkerPath);
            _logger.LogInformation("已从 PreRestore 快照完成自动安全回退。");
            return true;
        }
        finally
        {
            TryDeleteDirectory(recoverDir);
        }
    }

    private async Task<BackupCreateResult> CreateBackupCoreAsync(
        string? destinationZipPath,
        string kind,
        CancellationToken ct)
    {
        _storage.EnsureDirectoriesExist();

        if (!File.Exists(_storage.DatabasePath))
        {
            throw new BusinessException(
                BizErrorCode.BackupVerificationFailed,
                $"源数据库不存在，无法创建备份：{_storage.DatabasePath}");
        }

        var targetArchive = ResolveTargetArchivePath(destinationZipPath, kind);
        var tempArchive = targetArchive + $".{Guid.NewGuid():N}.tmp";
        var workDir = Path.Combine(_storage.StagingDirectory, $"backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var backupDbPath = Path.Combine(workDir, "nexpos.db");
            await BackupSqliteDatabaseOnlineAsync(_storage.DatabasePath, backupDbPath, ct);

            var integrity = await CheckSqliteIntegrityAsync(backupDbPath, ct);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(
                    BizErrorCode.BackupVerificationFailed,
                    $"备份库完整性校验失败：{integrity}");
            }

            var migrationVersion = await ReadCurrentMigrationVersionAsync(backupDbPath, ct);
            var fileEntries = new List<BackupManifestFileEntry>
            {
                await BuildFileEntryAsync(workDir, backupDbPath, "nexpos.db", ct)
            };

            if (Directory.Exists(_storage.AssetsDirectory))
            {
                var targetAssetsDir = Path.Combine(workDir, "assets");
                var assetFiles = Directory.GetFiles(_storage.AssetsDirectory, "*", SearchOption.AllDirectories);
                Array.Sort(assetFiles, StringComparer.OrdinalIgnoreCase);

                foreach (var srcFile in assetFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var relAssetPath = Path.GetRelativePath(_storage.AssetsDirectory, srcFile);
                    var stagedAssetPath = Path.Combine(targetAssetsDir, relAssetPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedAssetPath)!);
                    File.Copy(srcFile, stagedAssetPath, overwrite: true);

                    var manifestRelPath = NormalizeRelativePath(Path.Combine("assets", relAssetPath));
                    fileEntries.Add(await BuildFileEntryAsync(workDir, stagedAssetPath, manifestRelPath, ct));
                }
            }

            var manifest = new BackupManifest(
                FormatVersion: CurrentFormatVersion,
                AppName: ExpectedAppName,
                AppVersion: typeof(BackupService).Assembly.GetName().Version?.ToString() ?? "1.0.0",
                DbMigrationVersion: migrationVersion,
                Kind: kind,
                CreatedAtUtc: DateTime.UtcNow,
                Files: fileEntries);

            var manifestPath = Path.Combine(workDir, "manifest.json");
            var manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
            await File.WriteAllTextAsync(manifestPath, manifestJson, ct);

            Directory.CreateDirectory(Path.GetDirectoryName(targetArchive)!);
            ZipFile.CreateFromDirectory(workDir, tempArchive, CompressionLevel.Optimal, includeBaseDirectory: false);
            File.Move(tempArchive, targetArchive, overwrite: true);

            _logger.LogInformation("热备创建成功：Archive={Archive}, Files={Count}, Migration={Migration}",
                targetArchive, fileEntries.Count, migrationVersion);

            return new BackupCreateResult(targetArchive, manifest);
        }
        finally
        {
            TryDeleteFile(tempArchive);
            TryDeleteDirectory(workDir);
        }
    }

    private async Task<BackupRestoreResult> RestoreFromExtractedDirectoryAsync(
        string sourceZipPath,
        string extractedDir,
        CancellationToken ct)
    {
        string? preRestorePath = null;
        if (File.Exists(_storage.DatabasePath))
        {
            var preBackup = await CreateBackupCoreAsync(destinationZipPath: null, kind: "PreRestore", ct);
            preRestorePath = preBackup.ArchivePath;
        }

        var marker = new RestoreStateMarker(
            State: "InProgress",
            StartedAtUtc: DateTime.UtcNow,
            SourceArchivePath: sourceZipPath,
            PreRestoreBackupPath: preRestorePath);
        await WriteTextAtomicAsync(
            _storage.RestoreStateMarkerPath,
            JsonSerializer.Serialize(marker, JsonOptions),
            ct);

        try
        {
            await SwapExtractedPayloadIntoLiveAsync(extractedDir, allowTestHook: true, ct);
            TryDeleteFile(_storage.RestoreStateMarkerPath);

            _logger.LogInformation("备份恢复完成：Source={Source}, PreRestore={PreRestore}",
                sourceZipPath, preRestorePath);

            return new BackupRestoreResult(true, sourceZipPath, preRestorePath, false, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "恢复过程中发生异常，开始执行安全回退...");

            var rolledBack = false;
            if (!string.IsNullOrWhiteSpace(preRestorePath) && File.Exists(preRestorePath))
            {
                var rollbackDir = Path.Combine(_storage.StagingDirectory, $"rollback_{Guid.NewGuid():N}");
                Directory.CreateDirectory(rollbackDir);
                try
                {
                    // STAB-05: 回退必须使用 CancellationToken.None，避免取消令牌中止安全回退
                    var (preManifest, preFailure) = await ExtractAndVerifyArchiveAsync(preRestorePath, rollbackDir, CancellationToken.None);
                    if (preFailure is null && preManifest is not null)
                    {
                        await SwapExtractedPayloadIntoLiveAsync(rollbackDir, allowTestHook: false, CancellationToken.None);
                        TryDeleteFile(_storage.RestoreStateMarkerPath);
                        rolledBack = true;
                        _logger.LogWarning("已自动回退至 PreRestore 快照：{PreRestore}", preRestorePath);
                    }
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogCritical(rollbackEx, "自动回退失败，保留恢复状态标记供下次启动重试。");
                }
                finally
                {
                    TryDeleteDirectory(rollbackDir);
                }
            }
            else if (preRestorePath is null)
            {
                TryDeleteFile(_storage.RestoreStateMarkerPath);
            }

            return new BackupRestoreResult(false, sourceZipPath, preRestorePath, rolledBack, ex.Message);
        }
    }

    private async Task SwapExtractedPayloadIntoLiveAsync(string extractedDir, bool allowTestHook, CancellationToken ct)
    {
        var stagedDbPath = Path.Combine(extractedDir, "nexpos.db");
        if (!File.Exists(stagedDbPath))
        {
            stagedDbPath = Path.Combine(extractedDir, "wanxiang.db");
        }
        if (!File.Exists(stagedDbPath))
        {
            throw new BusinessException(BizErrorCode.BackupRestoreFailed, "暂存目录缺少 nexpos.db。");
        }

        // STAB-05: 严格清理旧库的 -wal/-shm/-journal 侧车文件；若仍被并发读连接锁定则直接失败，严禁带着旧 WAL 覆盖主库导致损库
        await DeleteSqliteSidecarsStrictAsync(_storage.DatabasePath, ct);

        var tempTargetDb = _storage.DatabasePath + $".restoring_{Guid.NewGuid():N}";
        try
        {
            File.Copy(stagedDbPath, tempTargetDb, overwrite: true);
            File.Move(tempTargetDb, _storage.DatabasePath, overwrite: true);
            await DeleteSqliteSidecarsStrictAsync(_storage.DatabasePath, ct);
        }
        finally
        {
            TryDeleteFile(tempTargetDb);
        }

        if (allowTestHook)
        {
            _beforeAssetsSwapHook?.Invoke();
        }

        var stagedAssetsDir = Path.Combine(extractedDir, "assets");
        var backupOldAssetsDir = _storage.AssetsDirectory + $".old_{Guid.NewGuid():N}";
        var movedOldAssets = false;

        try
        {
            if (Directory.Exists(_storage.AssetsDirectory))
            {
                Directory.Move(_storage.AssetsDirectory, backupOldAssetsDir);
                movedOldAssets = true;
            }

            Directory.CreateDirectory(_storage.AssetsDirectory);
            if (Directory.Exists(stagedAssetsDir))
            {
                CopyDirectoryRecursive(stagedAssetsDir, _storage.AssetsDirectory);
            }

            var liveIntegrity = await CheckSqliteIntegrityAsync(_storage.DatabasePath, ct);
            if (!string.Equals(liveIntegrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(BizErrorCode.BackupRestoreFailed, $"恢复后数据库完整性校验失败：{liveIntegrity}");
            }

            await EnforceWalAndFullSyncAsync(_storage.DatabasePath, ct);

            // A-08: 恢复旧版本 Schema 备份后自动补齐 EF Core 增量迁移并刷新连接池，防止运行期报缺表/缺列
            var migrateOptions = new DbContextOptionsBuilder<WanxiangDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _storage.DatabasePath, Pooling = false }.ToString())
                .Options;
            await using (var migrateCtx = new WanxiangDbContext(migrateOptions))
            {
                await migrateCtx.Database.MigrateAsync(ct);
            }
            SqliteConnection.ClearAllPools();

            TryDeleteDirectory(backupOldAssetsDir);
        }
        catch
        {
            if (movedOldAssets && Directory.Exists(backupOldAssetsDir))
            {
                try
                {
                    TryDeleteDirectory(_storage.AssetsDirectory);
                    Directory.Move(backupOldAssetsDir, _storage.AssetsDirectory);
                }
                catch (Exception restoreAssetsEx)
                {
                    _logger.LogWarning(restoreAssetsEx, "回退原 assets 目录失败（保留在 {OldDir}）", backupOldAssetsDir);
                }
            }
            throw;
        }
    }

    private async Task<(BackupManifest? Manifest, string? FailureReason)> ExtractAndVerifyArchiveAsync(
        string zipPath,
        string extractDir,
        CancellationToken ct)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > 50_000)
            {
                return (null, "备份包内文件条目数超出安全上限（50,000），已拒绝解压。");
            }

            var fullExtractRoot = Path.GetFullPath(extractDir);
            if (!fullExtractRoot.EndsWith(Path.DirectorySeparatorChar))
            {
                fullExtractRoot += Path.DirectorySeparatorChar;
            }

            long totalExtractedBytes = 0;
            var actualFiles = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();

                var sanitizedRelative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                var destinationPath = Path.GetFullPath(Path.Combine(fullExtractRoot, sanitizedRelative));
                if (!destinationPath.StartsWith(fullExtractRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return (null, $"检测到非法路径穿越条目：{entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                await using var entryStream = entry.Open();
                await using var outputStream = File.Create(destinationPath);

                var buffer = new byte[81920];
                int read;
                while ((read = await entryStream.ReadAsync(buffer, ct)) > 0)
                {
                    totalExtractedBytes += read;
                    if (totalExtractedBytes > MaxExtractedTotalBytes)
                    {
                        return (null, "备份包解压总大小超出安全上限，怀疑存在 Zip Bomb。");
                    }

                    await outputStream.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                var normalizedRel = NormalizeRelativePath(entry.FullName);
                actualFiles[normalizedRel] = destinationPath;
            }

            if (!actualFiles.TryGetValue("manifest.json", out var manifestPath))
            {
                return (null, "备份包缺少 manifest.json。");
            }

            var manifestJson = await File.ReadAllTextAsync(manifestPath, ct);
            var manifest = JsonSerializer.Deserialize<BackupManifest>(manifestJson, JsonOptions);
            if (manifest is null)
            {
                return (null, "manifest.json 反序列化为空。");
            }

            var isAcceptedApp = string.Equals(manifest.AppName, ExpectedAppName, StringComparison.Ordinal) ||
                                string.Equals(manifest.AppName, LegacyAppName, StringComparison.Ordinal);
            if (!isAcceptedApp || manifest.FormatVersion != CurrentFormatVersion)
            {
                return (null, $"备份清单标识不匹配：AppName={manifest.AppName}, FormatVersion={manifest.FormatVersion}");
            }

            var manifestPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in manifest.Files)
            {
                var rel = NormalizeRelativePath(entry.RelativePath);
                manifestPaths.Add(rel);

                if (!actualFiles.TryGetValue(rel, out var localFilePath) || !File.Exists(localFilePath))
                {
                    return (null, $"备份包缺少清单声明的文件：{rel}");
                }

                var info = new FileInfo(localFilePath);
                if (info.Length != entry.SizeBytes)
                {
                    return (null, $"文件大小与清单不符：{rel}（预期 {entry.SizeBytes}，实际 {info.Length}）");
                }

                var actualHash = await ComputeSha256Async(localFilePath, ct);
                if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return (null, $"文件 SHA-256 校验不匹配：{rel}");
                }
            }

            var dbRelPath = manifestPaths.Contains("nexpos.db")
                ? "nexpos.db"
                : manifestPaths.Contains("wanxiang.db")
                    ? "wanxiang.db"
                    : null;
            if (dbRelPath is null)
            {
                return (null, "manifest.json 未声明主数据库文件 nexpos.db（或兼容旧版 wanxiang.db）。");
            }

            foreach (var actualRel in actualFiles.Keys)
            {
                if (!string.Equals(actualRel, "manifest.json", StringComparison.Ordinal) &&
                    !manifestPaths.Contains(actualRel))
                {
                    return (null, $"备份包包含未在 manifest.json 声明的额外文件：{actualRel}");
                }
            }

            var extractedDbPath = actualFiles[dbRelPath];
            var integrity = await CheckSqliteIntegrityAsync(extractedDbPath, ct);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return (manifest, $"备份数据库 SQLite integrity_check 失败：{integrity}");
            }

            return (manifest, null);
        }
        catch (InvalidDataException ex)
        {
            return (null, $"ZIP 压缩包格式损坏：{ex.Message}");
        }
        catch (JsonException ex)
        {
            return (null, $"manifest.json 格式损坏：{ex.Message}");
        }
        catch (SqliteException ex)
        {
            return (null, $"备份数据库文件损坏或非有效 SQLite 库：{ex.Message}");
        }
    }

    private string ResolveTargetArchivePath(string? destinationZipPath, string kind)
    {
        if (!string.IsNullOrWhiteSpace(destinationZipPath))
        {
            return Path.GetFullPath(destinationZipPath);
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var baseDir = string.Equals(kind, "PreRestore", StringComparison.OrdinalIgnoreCase)
            ? _storage.PreRestoreDirectory
            : BackupDirectoryPath;

        var prefix = kind switch
        {
            "PreRestore" => "NexPOS_PreRestore_",
            "PreMigration" => "NexPOS_PreMigration_",
            _ => "NexPOS_Backup_"
        };

        var candidate = Path.Combine(baseDir, $"{prefix}{stamp}.zip");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        return Path.Combine(baseDir, $"{prefix}{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..4]}.zip");
    }

    private static async Task BackupSqliteDatabaseOnlineAsync(string sourcePath, string destPath, CancellationToken ct)
    {
        // 在线备份遇到瞬时写锁（SQLITE_BUSY=5）时有限重试：并行测试或后台任务可能正在收尾写事务。
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            await using var sourceConn = new SqliteConnection($"Data Source={sourcePath};Pooling=False;Default Timeout=30");
            await using var destConn = new SqliteConnection($"Data Source={destPath};Pooling=False;");
            await sourceConn.OpenAsync(ct);
            await destConn.OpenAsync(ct);
            await using (var pragma = sourceConn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA busy_timeout = 5000;";
                await pragma.ExecuteNonQueryAsync(ct);
            }

            try
            {
                sourceConn.BackupDatabase(destConn);
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 5 && attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), ct);
            }
        }
    }

    private static async Task<string> CheckSqliteIntegrityAsync(string dbPath, CancellationToken ct)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;");
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToString(result)?.Trim() ?? string.Empty;
    }

    private static async Task EnforceWalAndFullSyncAsync(string dbPath, CancellationToken ct)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;");
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string> ReadCurrentMigrationVersionAsync(string dbPath, CancellationToken ct)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False;");
        await conn.OpenAsync(ct);
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory';";
        var hasHistory = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) > 0;
        if (!hasHistory)
        {
            return "none";
        }

        await using var verCmd = conn.CreateCommand();
        verCmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
        return Convert.ToString(await verCmd.ExecuteScalarAsync(ct)) ?? "none";
    }

    private static async Task<BackupManifestFileEntry> BuildFileEntryAsync(
        string baseDir,
        string fullFilePath,
        string relativePath,
        CancellationToken ct)
    {
        var size = new FileInfo(fullFilePath).Length;
        var hash = await ComputeSha256Async(fullFilePath, ct);
        return new BackupManifestFileEntry(relativePath, size, hash);
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hashBytes);
    }

    private static string NormalizeRelativePath(string path)
        => path.Replace('\\', '/').TrimStart('/');

    private static async Task WriteTextAtomicAsync(string targetPath, string content, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, content, ct);
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmp);
        }
    }

    private static async Task DeleteSqliteSidecarsStrictAsync(string dbPath, CancellationToken ct)
    {
        var sidecars = new[] { dbPath + "-wal", dbPath + "-shm", dbPath + "-journal" };
        const int maxAttempts = 5;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            SqliteConnection.ClearAllPools();
            IOException? lastError = null;
            foreach (var sidecar in sidecars)
            {
                if (!File.Exists(sidecar))
                {
                    continue;
                }

                try
                {
                    File.Delete(sidecar);
                }
                catch (IOException ex)
                {
                    lastError = ex;
                }
            }

            if (lastError is null)
            {
                return;
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(120 * attempt, ct);
            }
            else
            {
                throw new BusinessException(
                    BizErrorCode.BackupRestoreFailed,
                    $"数据库侧车文件正被其他连接占用，无法安全切换（请关闭正在运行的后台查询或稍后重试）：{lastError.Message}",
                    lastError);
            }
        }
    }

    private static void DeleteSqliteSidecars(string dbPath)
    {
        TryDeleteFile(dbPath + "-wal");
        TryDeleteFile(dbPath + "-shm");
        TryDeleteFile(dbPath + "-journal");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(destinationDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best effort cleanup
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // best effort cleanup
        }
    }

    private sealed record RestoreStateMarker(
        string State,
        DateTime StartedAtUtc,
        string SourceArchivePath,
        string? PreRestoreBackupPath);
}
