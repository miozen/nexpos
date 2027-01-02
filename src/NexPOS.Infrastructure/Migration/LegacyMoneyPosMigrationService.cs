using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.Persistence;

namespace NexPOS.Infrastructure.LegacyImport;

/// <summary>
/// R4.1 旧版 MoneyPOS 真实备份兼容迁移工具（方案 A：无 MariaDB 依赖）与零误差对账引擎。
/// </summary>
public sealed class LegacyMoneyPosMigrationService : ILegacyMigrationService
{
    private const long MaxExtractedTotalBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxZipEntries = 50_000;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly NexPosStorageOptions _storage;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly IBackupService _backupService;
    private readonly ILogger<LegacyMoneyPosMigrationService> _logger;

    public LegacyMoneyPosMigrationService(
        NexPosStorageOptions storage,
        IWriteCoordinator writeCoordinator,
        IBackupService backupService,
        ILogger<LegacyMoneyPosMigrationService> logger)
    {
        _storage = storage;
        _writeCoordinator = writeCoordinator;
        _backupService = backupService;
        _logger = logger;
    }

    public Task<LegacyMigrationReport> DryRunAndReconcileAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
        => Task.Run(() => ExecuteCoreAsync(legacyZipPath, switchToLive: false, progress, ct), ct);

    public Task<LegacyMigrationReport> MigrateAndSwitchAsync(
        string legacyZipPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
        => Task.Run(() => ExecuteCoreAsync(legacyZipPath, switchToLive: true, progress, ct), ct);

    private async Task<LegacyMigrationReport> ExecuteCoreAsync(
        string legacyZipPath,
        bool switchToLive,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(legacyZipPath) || !File.Exists(legacyZipPath))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "旧版备份 ZIP 文件不存在。");
        }

        Directory.CreateDirectory(_storage.StagingDirectory);
        var stagingRoot = Path.Combine(_storage.StagingDirectory, $"nexpos_r41_{Guid.NewGuid():N}");
        var extractDir = Path.Combine(stagingRoot, "extract");
        var stagingDbPath = Path.Combine(stagingRoot, "nexpos.db");
        var stagingAssetsDir = Path.Combine(stagingRoot, "assets");
        Directory.CreateDirectory(extractDir);
        Directory.CreateDirectory(stagingAssetsDir);

        try
        {
            // 1. 安全解压（防护 Zip Slip 与 Zip Bomb）
            progress?.Report($"[1/6] 正在校验并解压备份归档：{Path.GetFileName(legacyZipPath)}...");
            ExtractZipSafely(legacyZipPath, extractDir);
            var contentRoot = ResolveContentRoot(extractDir);

            // 2. 读取 Manifest 与定位 SQL 文件
            var (manifestFound, appVersion, backupTime) = ReadManifest(contentRoot);
            var sqlPath = FindSqlDumpFile(contentRoot);
            var sqlBytes = new FileInfo(sqlPath).Length;
            progress?.Report($"[2/6] 已读取归档清单（版本 {appVersion}，备份时间 {backupTime}），正在解析 SQL 数据（{sqlBytes / 1024.0 / 1024.0:0.##} MB）...");

            // 3. 流式状态机解析 SQL
            var parser = new MariaDbDumpParser();
            var sourceTables = new Dictionary<string, List<Dictionary<string, string?>>>(StringComparer.OrdinalIgnoreCase);
            long parsedTotalRows = 0;
            using (var reader = new StreamReader(sqlPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                parser.Parse(reader, (table, cols, values) =>
                {
                    if (!sourceTables.TryGetValue(table, out var list))
                    {
                        list = [];
                        sourceTables[table] = list;
                    }

                    var row = new Dictionary<string, string?>(cols.Count, StringComparer.OrdinalIgnoreCase);
                    var count = Math.Min(cols.Count, values.Count);
                    for (var i = 0; i < count; i++)
                    {
                        row[cols[i]] = values[i];
                    }

                    list.Add(row);
                    parsedTotalRows++;
                });
            }

            // 4. 识别源 Schema 版本与校验单店租户唯一性
            var schemaVersion = DetectSchemaVersion(sourceTables);
            var detectedTenants = ValidateSingleTenantGuard(sourceTables);
            progress?.Report($"[3/6] SQL 解析完成（共 {sourceTables.Count} 张有数据表、{parsedTotalRows:N0} 行，Schema {schemaVersion}），正在初始化隔离数据库...");

            // 5. 复制 assets/ 到隔离目录并统计源/目标文件与字节数
            var (assetsSourceCount, assetsSourceBytes, assetsTargetCount, assetsTargetBytes) =
                CopyAssetsToStaging(contentRoot, stagingAssetsDir);

            // 6. 在隔离目录创建目标 SQLite 并执行全量 EF Core 迁移
            var optionsBuilder = new DbContextOptionsBuilder<NexPosDbContext>();
            optionsBuilder.UseSqlite(
                $"Data Source={stagingDbPath};Pooling=False;",
                sqlite => sqlite.MigrationsAssembly(typeof(NexPosDbContext).Assembly.FullName));
            await using (var db = new NexPosDbContext(optionsBuilder.Options))
            {
                await db.Database.MigrateAsync(ct);
            }

            // 7. 导入全部业务表到隔离 SQLite
            progress?.Report($"[4/6] 正在转换并导入全部业务表及 {assetsSourceCount} 个图片资源到隔离库...");
            var warnings = new List<string>();
            int legacyBcryptUsers;
            await using (var conn = new SqliteConnection($"Data Source={stagingDbPath};Pooling=False;"))
            {
                await conn.OpenAsync(ct);
                await ExecNonQueryAsync(conn, "PRAGMA foreign_keys = OFF;", ct);
                await ExecNonQueryAsync(conn, "PRAGMA synchronous = OFF;", ct);

                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
                try
                {
                    legacyBcryptUsers = ImportAllTables(conn, tx, sourceTables, warnings);
                    await tx.CommitAsync(ct);
                }
                catch
                {
                    await tx.RollbackAsync(ct);
                    throw;
                }

                await ExecNonQueryAsync(conn, "PRAGMA foreign_keys = ON;", ct);
                var integrity = Convert.ToString(await ExecScalarAsync(conn, "PRAGMA integrity_check;", ct)) ?? string.Empty;
                if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessException(BizErrorCode.MigrationFailed, $"临时 SQLite 完整性校验失败：{integrity}");
                }

                // STAB-22: 补做外键一致性抽检，记录孤儿引用预警，防止后续 EF 更新命中 787 约束错误
                var fkViolations = 0;
                await using (var fkCmd = conn.CreateCommand())
                {
                    fkCmd.CommandText = "PRAGMA foreign_key_check;";
                    await using var fkReader = await fkCmd.ExecuteReaderAsync(ct);
                    while (await fkReader.ReadAsync(ct))
                    {
                        fkViolations++;
                    }
                }
                if (fkViolations > 0)
                {
                    warnings.Add($"旧版数据存在 {fkViolations} 条外键孤儿记录（历史表关联已保留原样，建议迁移后核查）。");
                }
            }

            // 8. 逐表行数 + 核心金额/库存汇总零误差对账
            progress?.Report("[5/6] 隔离库导入完成，正在执行逐表行数与核心金额/库存零误差对账...");
            var (tableRecs, metricRecs) = await ReconcileAsync(stagingDbPath, sourceTables, warnings, ct);
            var assetsMatched = assetsSourceCount == assetsTargetCount && assetsSourceBytes == assetsTargetBytes;
            var allDirectTablesMatched = tableRecs.Where(x => x.Category == "直接迁移").All(x => x.RowCountMatched);
            var allMetricsMatched = metricRecs.All(x => x.Matched);
            var passed = allDirectTablesMatched && allMetricsMatched && assetsMatched;

            string? preRestorePath = null;
            var switched = false;
            if (switchToLive)
            {
                if (!passed)
                {
                    throw new BusinessException(
                        BizErrorCode.MigrationFailed,
                        "旧版备份零误差对账未通过，已中止切换并丢弃临时库，当前生产数据库未受任何影响。");
                }

                // 9. 切换前强制创建 PreRestore 安全热备点（注意：CreateBackupAsync 内部自行获取写锁，此处不可嵌套持锁！）
                progress?.Report("[6/6] 零误差对账全部通过！正在创建恢复前保护快照并原子切换数据库...");
                var preBackup = await _backupService.CreateBackupAsync(kind: "PreRestore", ct: ct);
                preRestorePath = preBackup.ArchivePath;

                // 10. 仅在最终毫秒级切换阶段获取写锁（绝不与 CreateBackupAsync 嵌套持锁）
                await _writeCoordinator.ExecuteWriteAsync(async token =>
                {
                    if (await PreserveLiveAdminPasswordIfAllLegacyAsync(stagingDbPath, token))
                    {
                        warnings.Add("防锁死保护：已为内置管理员 admin 沿用当前 NexPOS 登录密码（其余旧版 BCrypt 员工账号仍按 D-018 需由管理员重置）。");
                    }

                    SwapLiveDatabaseAndAssets(stagingDbPath, stagingAssetsDir, preRestorePath);
                }, ct);

                switched = true;
            }
            else
            {
                progress?.Report("[6/6] 对账预检完成（未修改当前数据库）。");
            }

            sw.Stop();
            var summary = BuildSummaryText(
                passed, switched, appVersion, schemaVersion, backupTime,
                tableRecs, metricRecs, assetsSourceCount, assetsSourceBytes, legacyBcryptUsers, sw.ElapsedMilliseconds);

            var report = new LegacyMigrationReport(
                Succeeded: passed,
                SwitchedToLive: switched,
                SourceZipPath: legacyZipPath,
                SourceAppVersion: appVersion,
                SourceBackupTime: backupTime,
                SourceSchemaVersion: schemaVersion,
                ManifestFound: manifestFound,
                DetectedTenantIds: detectedTenants,
                AssetsSourceCount: assetsSourceCount,
                AssetsTargetCount: assetsTargetCount,
                AssetsSourceBytes: assetsSourceBytes,
                AssetsTargetBytes: assetsTargetBytes,
                CloudSyncDisabledForSafety: true,
                LegacyBcryptUserCount: legacyBcryptUsers,
                Tables: tableRecs,
                Metrics: metricRecs,
                Warnings: warnings,
                PreRestoreZipPath: preRestorePath,
                ElapsedMs: sw.ElapsedMilliseconds,
                SummaryText: summary);

            if (switched)
            {
                try
                {
                    var reportPath = Path.Combine(
                        _backupService.BackupDirectoryPath,
                        $"LegacyMigration_Report_{DateTime.Now:yyyyMMdd_HHmmss}.json");
                    await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, JsonOptions), ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "落盘迁移对账报告失败（不影响已完成的数据切换）。");
                }
            }

            return report;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteDirectory(stagingRoot);
        }
    }

    private async Task<bool> PreserveLiveAdminPasswordIfAllLegacyAsync(string stagingDbPath, CancellationToken ct)
    {
        if (!File.Exists(_storage.DatabasePath))
        {
            return false;
        }

        string? liveAdminHash = null;
        await using (var liveConn = new SqliteConnection($"Data Source={_storage.DatabasePath};Pooling=False;"))
        {
            await liveConn.OpenAsync(ct);
            await using var cmd = liveConn.CreateCommand();
            cmd.CommandText = "SELECT password_hash FROM app_user WHERE lower(username) = 'admin' LIMIT 1;";
            liveAdminHash = Convert.ToString(await cmd.ExecuteScalarAsync(ct));
        }

        if (string.IsNullOrWhiteSpace(liveAdminHash) || !liveAdminHash.StartsWith("$wx-pbkdf2$", StringComparison.Ordinal))
        {
            return false;
        }

        await using var stageConn = new SqliteConnection($"Data Source={stagingDbPath};Pooling=False;");
        await stageConn.OpenAsync(ct);
        var pbkdf2AdminCount = Convert.ToInt64(await ExecScalarAsync(
            stageConn,
            "SELECT COUNT(*) FROM app_user u INNER JOIN user_role ur ON u.id = ur.user_id INNER JOIN role r ON ur.role_id = r.id WHERE r.is_admin = 1 AND u.enabled = 1 AND u.password_hash LIKE '$wx-pbkdf2$%';",
            ct));
        if (pbkdf2AdminCount > 0)
        {
            return false;
        }

        await using var updateCmd = stageConn.CreateCommand();
        updateCmd.CommandText = "UPDATE app_user SET password_hash = $h, must_change_password = 0 WHERE lower(username) = 'admin';";
        updateCmd.Parameters.AddWithValue("$h", liveAdminHash);
        var updated = await updateCmd.ExecuteNonQueryAsync(ct);
        return updated > 0;
    }

    private void SwapLiveDatabaseAndAssets(string stagingDbPath, string stagingAssetsDir, string preRestoreZipPath)
    {
        SqliteConnection.ClearAllPools();
        var liveDb = _storage.DatabasePath;
        var liveDir = Path.GetDirectoryName(liveDb)!;
        Directory.CreateDirectory(liveDir);

        var backupOldDb = liveDb + $".old_{Guid.NewGuid():N}";
        var tempNewDb = liveDb + $".migrating_{Guid.NewGuid():N}";
        var backupOldAssets = _storage.AssetsDirectory + $".old_{Guid.NewGuid():N}";
        var backedUpDb = false;
        var movedOldAssets = false;

        try
        {
            // A-09: 删侧车前先对现有库执行 wal_checkpoint(TRUNCATE)，防止未落盘 WAL 帧在回退副本中丢失
            if (File.Exists(liveDb))
            {
                var ckConnStr = new SqliteConnectionStringBuilder { DataSource = liveDb, Pooling = false }.ToString();
                using var ckConn = new SqliteConnection(ckConnStr);
                ckConn.Open();
                using var ckCmd = ckConn.CreateCommand();
                ckCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                ckCmd.ExecuteNonQuery();
            }

            // STAB-05: 严格清理 -wal/-shm/-journal 侧车文件（含短暂重试），杜绝旧 WAL 污染迁移库
            DeleteSidecarsStrict(liveDb);

            if (File.Exists(liveDb))
            {
                File.Copy(liveDb, backupOldDb, overwrite: true);
                backedUpDb = true;
            }

            File.Copy(stagingDbPath, tempNewDb, overwrite: true);
            File.Move(tempNewDb, liveDb, overwrite: true);
            DeleteSidecarsStrict(liveDb);

            if (Directory.Exists(_storage.AssetsDirectory))
            {
                Directory.Move(_storage.AssetsDirectory, backupOldAssets);
                movedOldAssets = true;
            }

            Directory.CreateDirectory(_storage.AssetsDirectory);
            if (Directory.Exists(stagingAssetsDir))
            {
                CopyDirectoryRecursive(stagingAssetsDir, _storage.AssetsDirectory);
            }

            // STAB-05: 切换后验证完整性并恢复 WAL + FULL 持久化安全模式
            using (var verifyConn = new SqliteConnection($"Data Source={liveDb};Pooling=False;"))
            {
                verifyConn.Open();
                using var pragmaCmd = verifyConn.CreateCommand();
                pragmaCmd.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;";
                pragmaCmd.ExecuteNonQuery();

                using var checkCmd = verifyConn.CreateCommand();
                checkCmd.CommandText = "PRAGMA integrity_check;";
                var integrity = Convert.ToString(checkCmd.ExecuteScalar()) ?? string.Empty;
                if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"迁移库切换后完整性校验失败：{integrity}");
                }
            }

            SqliteConnection.ClearAllPools();
            TryDeleteFileQuiet(backupOldDb);
            TryDeleteDirectoryQuiet(backupOldAssets);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "切换旧版迁移数据库/assets 失败，正在执行原地自动回退（PreRestore={PreRestore}）。", preRestoreZipPath);
            try
            {
                SqliteConnection.ClearAllPools();
                if (backedUpDb && File.Exists(backupOldDb))
                {
                    TryDeleteSidecarsQuiet(liveDb);
                    File.Move(backupOldDb, liveDb, overwrite: true);
                }

                if (movedOldAssets && Directory.Exists(backupOldAssets))
                {
                    TryDeleteDirectoryQuiet(_storage.AssetsDirectory);
                    Directory.Move(backupOldAssets, _storage.AssetsDirectory);
                }
            }
            catch (Exception rbEx)
            {
                _logger.LogCritical(rbEx, "旧版迁移切换失败后自动回退亦失败，请使用 PreRestore 快照手工恢复：{PreRestore}", preRestoreZipPath);
            }
            finally
            {
                TryDeleteFileQuiet(tempNewDb);
            }

            throw new BusinessException(
                BizErrorCode.BackupRestoreFailed,
                $"切换迁移数据失败，已回退原库（并保留 PreRestore 快照：{preRestoreZipPath}）：{ex.Message}",
                ex);
        }
    }

    private static void DeleteSidecarsStrict(string dbPath)
    {
        var sidecars = new[] { dbPath + "-wal", dbPath + "-shm", dbPath + "-journal" };
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            SqliteConnection.ClearAllPools();
            IOException? lastEx = null;
            foreach (var sidecar in sidecars)
            {
                if (!File.Exists(sidecar)) continue;
                try { File.Delete(sidecar); }
                catch (IOException ex) { lastEx = ex; }
            }

            if (lastEx is null) return;
            if (attempt < 5) Thread.Sleep(100 * attempt);
            else throw lastEx;
        }
    }

    private static void TryDeleteSidecarsQuiet(string dbPath)
    {
        TryDeleteFileQuiet(dbPath + "-wal");
        TryDeleteFileQuiet(dbPath + "-shm");
        TryDeleteFileQuiet(dbPath + "-journal");
    }

    private static void TryDeleteFileQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectoryQuiet(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static int ImportAllTables(
        SqliteConnection conn,
        SqliteTransaction tx,
        Dictionary<string, List<Dictionary<string, string?>>> src,
        List<string> warnings)
    {
        var nowIso = FormatUtcIso(DateTime.UtcNow);
        List<Dictionary<string, string?>> Rows(string table)
            => src.TryGetValue(table, out var list) ? list : [];

        // 1. sys_role -> role
        var adminRoleIds = new HashSet<long>();
        foreach (var r in Rows("sys_role"))
        {
            var id = GetLong(r, "id");
            var code = GetStr(r, "role_code", $"ROLE_{id}").Trim().ToUpperInvariant();
            var name = GetStr(r, "role_name", code);
            var isAdmin = code is "SUPER_ADMIN" or "ADMIN";
            if (isAdmin) adminRoleIds.Add(id);

            Insert(conn, tx,
                "INSERT INTO role (id, role_code, role_name, description, enabled, is_builtin, is_admin) VALUES ($id,$code,$name,$desc,$en,$bi,$adm)",
                ("$id", id), ("$code", code), ("$name", name),
                ("$desc", GetStrNull(r, "description")),
                ("$en", GetBoolInt(r, "enabled", true)),
                ("$bi", isAdmin ? 1 : 0),
                ("$adm", isAdmin ? 1 : 0));
        }

        // 2. sys_user -> app_user
        var legacyBcryptCount = 0;
        foreach (var r in Rows("sys_user"))
        {
            var id = GetLong(r, "id");
            var username = GetStr(r, "username", $"user_{id}").Trim();
            var displayName = GetStr(r, "nickname", username);
            if (string.IsNullOrWhiteSpace(displayName)) displayName = username;
            var pwd = GetStr(r, "password", string.Empty);
            if (pwd.StartsWith("$2a$", StringComparison.Ordinal) || pwd.StartsWith("$2b$", StringComparison.Ordinal) || pwd.StartsWith("$2y$", StringComparison.Ordinal))
            {
                legacyBcryptCount++;
            }

            var isBuiltin = string.Equals(username, "admin", StringComparison.OrdinalIgnoreCase);
            Insert(conn, tx,
                "INSERT INTO app_user (id, username, display_name, password_hash, enabled, must_change_password, is_builtin, last_login_at_utc, created_at_utc, updated_at_utc) VALUES ($id,$u,$dn,$pw,$en,$mc,$bi,$ll,$ct,$ut)",
                ("$id", id), ("$u", username), ("$dn", displayName), ("$pw", pwd),
                ("$en", GetBoolInt(r, "enabled", true)),
                ("$mc", GetBoolInt(r, "init_login", false)),
                ("$bi", isBuiltin ? 1 : 0),
                ("$ll", GetDateTimeIsoNull(r, "last_time")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 3. sys_user_role_relation -> user_role
        var seenUserRole = new HashSet<(long, long)>();
        foreach (var r in Rows("sys_user_role_relation"))
        {
            var uid = GetLong(r, "user_id");
            var rid = GetLong(r, "role_id");
            if (seenUserRole.Add((uid, rid)))
            {
                Insert(conn, tx, "INSERT INTO user_role (user_id, role_id) VALUES ($u,$r)", ("$u", uid), ("$r", rid));
            }
        }

        // 4. role_permission (超管角色授予全量 PermissionCatalog，其他角色按旧权限码映射)
        var legacyPermCodeById = new Dictionary<long, string>();
        foreach (var x in Rows("sys_permission"))
        {
            legacyPermCodeById[GetLong(x, "id")] = GetStr(x, "permission", string.Empty);
        }
        var seenRolePerm = new HashSet<(long, string)>();
        foreach (var adminRid in adminRoleIds)
        {
            foreach (var code in PermissionCatalog.AllCodes)
            {
                if (seenRolePerm.Add((adminRid, code)))
                {
                    Insert(conn, tx, "INSERT INTO role_permission (role_id, permission_code) VALUES ($r,$c)", ("$r", adminRid), ("$c", code));
                }
            }
        }

        foreach (var r in Rows("sys_role_permission_relation"))
        {
            var rid = GetLong(r, "role_id");
            var pid = GetLong(r, "permission_id");
            if (!legacyPermCodeById.TryGetValue(pid, out var legacyCode)) continue;
            var mapped = MapLegacyPermissionCode(legacyCode);
            if (mapped is not null && seenRolePerm.Add((rid, mapped)))
            {
                Insert(conn, tx, "INSERT INTO role_permission (role_id, permission_code) VALUES ($r,$c)", ("$r", rid), ("$c", mapped));
            }
        }

        // 5. sys_dict & sys_dict_detail (+ 同步 memberType 到 member_level)
        foreach (var r in Rows("sys_dict"))
        {
            Insert(conn, tx,
                "INSERT INTO sys_dict (id, dict_name, dict_desc, created_at_utc, updated_at_utc) VALUES ($id,$n,$d,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$n", GetStr(r, "dict_name", string.Empty)),
                ("$d", GetStrNull(r, "dict_desc")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        var memberLevelCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Rows("sys_dict_detail"))
        {
            var id = GetLong(r, "id");
            var dict = GetStr(r, "dict", string.Empty);
            var val = GetStr(r, "value", string.Empty);
            var cn = GetStr(r, "cn_desc", val);
            var sort = GetInt(r, "sort", 0);
            var hidden = GetBoolInt(r, "hidden", false);
            var ct = GetDateTimeIso(r, "create_time", nowIso);
            var ut = GetDateTimeIso(r, "update_time", nowIso);

            Insert(conn, tx,
                "INSERT INTO sys_dict_detail (id, dict, value, cn_desc, en_desc, sort, hidden, created_at_utc, updated_at_utc) VALUES ($id,$dict,$val,$cn,$en,$sort,$hid,$ct,$ut)",
                ("$id", id), ("$dict", dict), ("$val", val), ("$cn", cn),
                ("$en", GetStrNull(r, "en_desc")), ("$sort", sort), ("$hid", hidden), ("$ct", ct), ("$ut", ut));

            if (string.Equals(dict, "memberType", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
            {
                var upper = val.Trim().ToUpperInvariant();
                if (memberLevelCodes.Add(upper))
                {
                    Insert(conn, tx,
                        "INSERT INTO member_level (level_code, display_name, sort_order, enabled, updated_at_utc) VALUES ($lc,$dn,$so,$en,$ut)",
                        ("$lc", upper), ("$dn", string.IsNullOrWhiteSpace(cn) ? upper : cn), ("$so", sort), ("$en", hidden == 0 ? 1 : 0), ("$ut", ut));
                }
            }
        }

        // 6. sys_print_config -> print_config + store_profile
        var printRows = Rows("sys_print_config");
        var shopName = "万象门店";
        string? shopPhone = null;
        string? shopAddress = null;
        foreach (var r in printRows)
        {
            shopName = GetStr(r, "shop_name", "万象门店");
            shopPhone = GetStrNull(r, "shop_phone");
            shopAddress = GetStrNull(r, "shop_address");
            Insert(conn, tx,
                "INSERT INTO print_config (id, header, welcome_text, footer_text, phone, address, auto_print, open_cash_drawer, feed_lines, updated_at_utc) VALUES ($id,$h,$w,$f,$p,$a,$ap,$od,4,$ut)",
                ("$id", GetLong(r, "id")),
                ("$h", shopName),
                ("$w", GetStrNull(r, "header_msg")),
                ("$f", GetStrNull(r, "footer_msg")),
                ("$p", shopPhone),
                ("$a", shopAddress),
                ("$ap", GetBoolInt(r, "auto_print", true)),
                ("$od", GetBoolInt(r, "open_drawer", true)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        Insert(conn, tx,
            "INSERT INTO store_profile (id, store_code, store_name, contact_phone, address, cash_float_amount, default_low_stock_threshold, created_at_utc, updated_at_utc) VALUES (1,'DEFAULT',$sn,$sp,$sa,0,5000,$ct,$ut)",
            ("$sn", string.IsNullOrWhiteSpace(shopName) ? "万象门店" : shopName),
            ("$sp", shopPhone),
            ("$sa", shopAddress),
            ("$ct", nowIso),
            ("$ut", nowIso));

        // 7. sys_brand_config -> brand_config (and lookup map for product_brand)
        var brandConfigByBrandKey = new Dictionary<string, (bool CouponEnabled, string LevelCodes)>(StringComparer.OrdinalIgnoreCase);
        var brandNameById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var x in Rows("gms_brand"))
        {
            brandNameById[GetLong(x, "id").ToString(CultureInfo.InvariantCulture)] = GetStr(x, "name", string.Empty);
        }
        foreach (var r in Rows("sys_brand_config"))
        {
            var brandKey = GetStr(r, "brand", string.Empty).Trim();
            var couponEnabled = GetBoolInt(r, "coupon_enabled", false) == 1;
            var levelCodes = GetStr(r, "level_codes", string.Empty);
            brandConfigByBrandKey[brandKey] = (couponEnabled, levelCodes);

            var displayName = brandNameById.TryGetValue(brandKey, out var bn) && !string.IsNullOrWhiteSpace(bn) ? bn : brandKey;
            Insert(conn, tx,
                "INSERT INTO brand_config (id, brand_code, brand_name, coupon_enabled, updated_at_utc) VALUES ($id,$bc,$bn,$ce,$ut)",
                ("$id", GetLong(r, "id")),
                ("$bc", brandKey),
                ("$bn", displayName),
                ("$ce", couponEnabled ? 1 : 0),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 8. sys_strategy -> business_strategy
        foreach (var r in Rows("sys_strategy"))
        {
            Insert(conn, tx,
                "INSERT INTO business_strategy (id, low_stock_alert_enabled, daily_backup_time, snapshot_refresh_minutes, cloud_sync_enabled, traffic_order_threshold, traffic_value_threshold, turnover_lead_time, turnover_target_days, dead_stock_days, weekly_analysis_days, monthly_analysis_days, updated_at_utc) VALUES ($id,1,'23:00',5,0,$tot,$tvt,$tlt,$ttd,$dsd,$wad,$mad,$ut)",
                ("$id", GetLong(r, "id")),
                ("$tot", ToMoneyInt(r, "traffic_order_threshold", 0m)),
                ("$tvt", ToMoneyInt(r, "traffic_value_threshold", 0m)),
                ("$tlt", GetInt(r, "turnover_lead_time", 3)),
                ("$ttd", GetInt(r, "turnover_target_days", 14)),
                ("$dsd", GetInt(r, "dead_stock_days", 60)),
                ("$wad", GetInt(r, "weekly_analysis_days", 7)),
                ("$mad", GetInt(r, "monthly_analysis_days", 30)),
                ("$ut", nowIso));
        }

        // 9. gms_brand -> product_brand
        foreach (var r in Rows("gms_brand"))
        {
            var id = GetLong(r, "id");
            var key = id.ToString(CultureInfo.InvariantCulture);
            var hasCfg = brandConfigByBrandKey.TryGetValue(key, out var cfg);
            Insert(conn, tx,
                "INSERT INTO product_brand (id, name, logo, description, coupon_enabled, level_codes, created_at_utc, updated_at_utc) VALUES ($id,$n,$l,$d,$ce,$lc,$ct,$ut)",
                ("$id", id),
                ("$n", GetStr(r, "name", $"品牌{id}")),
                ("$l", GetStrNull(r, "logo")),
                ("$d", GetStrNull(r, "description")),
                ("$ce", hasCfg && cfg.CouponEnabled ? 1 : 0),
                ("$lc", hasCfg ? cfg.LevelCodes : string.Empty),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 10. gms_goods_category -> product_category
        foreach (var r in Rows("gms_goods_category"))
        {
            Insert(conn, tx,
                "INSERT INTO product_category (id, parent_id, name, icon, created_at_utc, updated_at_utc) VALUES ($id,$pid,$n,$ic,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$pid", GetLong(r, "pid", 0)),
                ("$n", GetStr(r, "name", string.Empty)),
                ("$ic", GetStrNull(r, "icon")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 11. gms_goods -> product
        var goodsNameById = new Dictionary<long, string>();
        var goodsBarcodeById = new Dictionary<long, string>();
        var seenBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dupBarcodeCount = 0;
        foreach (var r in Rows("gms_goods"))
        {
            var id = GetLong(r, "id");
            var name = GetStr(r, "name", string.Empty);
            var rawBarcode = GetStr(r, "barcode", string.Empty).Trim();
            var barcode = string.IsNullOrWhiteSpace(rawBarcode) ? $"LEGACY-{id}" : rawBarcode;
            if (!seenBarcodes.Add(barcode))
            {
                dupBarcodeCount++;
                barcode = $"{barcode}#DUP{id}";
                seenBarcodes.Add(barcode);
            }
            goodsNameById[id] = name;
            goodsBarcodeById[id] = barcode;

            Insert(conn, tx,
                "INSERT INTO product (id, brand_id, category_id, barcode, name, pinyin, mnemonic_code, pic, unit, size, description, purchase_price, avg_cost_price, last_purchase_price, sale_price, vip_price, coupon, stock, sales, status, is_discount_participable, is_combo, created_at_utc, updated_at_utc) VALUES ($id,$bid,$cid,$bc,$n,$py,$mc,$pic,$u,$sz,$desc,$pp,$acp,$lpp,$sp,$vp,$cp,$st,$sa,$sta,$idp,$ic,$ct,$ut)",
                ("$id", id),
                ("$bid", GetLongNull(r, "brand_id")),
                ("$cid", GetLongNull(r, "category_id")),
                ("$bc", barcode),
                ("$n", name),
                ("$py", GetStrNull(r, "pinyin")),
                ("$mc", GetStrNull(r, "mnemonic_code")),
                ("$pic", GetStrNull(r, "pic")),
                ("$u", GetStrNull(r, "unit")),
                ("$sz", GetStrNull(r, "size")),
                ("$desc", GetStrNull(r, "description")),
                ("$pp", ToMoneyInt(r, "purchase_price", 0m)),
                ("$acp", ToMoneyInt(r, "avg_cost_price", GetDec(r, "purchase_price", 0m))),
                ("$lpp", ToMoneyInt(r, "last_purchase_price", GetDec(r, "purchase_price", 0m))),
                ("$sp", ToMoneyInt(r, "sale_price", 0m)),
                ("$vp", ToMoneyInt(r, "vip_price", 0m)),
                ("$cp", ToMoneyInt(r, "coupon", 0m)),
                ("$st", ToQtyInt(r, "stock", 0m)),
                ("$sa", GetLong(r, "sales", 0)),
                ("$sta", GetStr(r, "status", "SALE")),
                ("$idp", GetBoolInt(r, "is_discount_participable", true)),
                ("$ic", GetBoolInt(r, "is_combo", false)),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        if (dupBarcodeCount > 0)
        {
            warnings.Add($"检测到 {dupBarcodeCount} 个历史重复条码商品，已自动附加 #DUP<id> 后缀以完整保留所有商品与库存。");
        }

        // 12. gms_goods_combo -> product_combo
        foreach (var r in Rows("gms_goods_combo"))
        {
            Insert(conn, tx,
                "INSERT INTO product_combo (id, combo_goods_id, sub_goods_id, sub_goods_qty, created_at_utc) VALUES ($id,$cg,$sg,$sq,$ct)",
                ("$id", GetLong(r, "id")),
                ("$cg", GetLong(r, "combo_goods_id")),
                ("$sg", GetLong(r, "sub_goods_id")),
                ("$sq", GetInt(r, "sub_goods_qty", 1)),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 13. pos_sku_level_price -> sku_level_price
        foreach (var r in Rows("pos_sku_level_price"))
        {
            Insert(conn, tx,
                "INSERT INTO sku_level_price (id, sku_id, level_code, member_price, member_coupon, updated_at_utc) VALUES ($id,$sid,$lc,$mp,$mc,$ut)",
                ("$id", GetLong(r, "id")),
                ("$sid", GetLong(r, "sku_id")),
                ("$lc", GetStr(r, "level_id", string.Empty).Trim().ToUpperInvariant()),
                ("$mp", ToMoneyInt(r, "member_price", 0m)),
                ("$mc", ToMoneyInt(r, "member_coupon", 0m)),
                ("$ut", nowIso));
        }

        // 14. gms_inventory_doc & gms_inventory_doc_item & gms_stock_log & gms_turnover_warning_snapshot
        foreach (var r in Rows("gms_inventory_doc"))
        {
            Insert(conn, tx,
                "INSERT INTO inventory_doc (id, doc_no, doc_type, total_qty, total_amount, operator, remark, created_at_utc, updated_at_utc) VALUES ($id,$dn,$dt,$tq,$ta,$op,$rm,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$dn", GetStr(r, "doc_no", string.Empty)),
                ("$dt", GetStr(r, "doc_type", "INBOUND")),
                ("$tq", GetInt(r, "total_qty", 0)),
                ("$ta", ToMoneyInt(r, "total_amount", 0m)),
                ("$op", GetStr(r, "operator", GetStr(r, "create_by", "system"))),
                ("$rm", GetStrNull(r, "remark")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("gms_inventory_doc_item"))
        {
            Insert(conn, tx,
                "INSERT INTO inventory_doc_item (id, doc_no, goods_id, goods_name, barcode, change_qty, cost_price, pre_stock, after_stock, created_at_utc, updated_at_utc) VALUES ($id,$dn,$gid,$gn,$bc,$cq,$cp,$ps,$as,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$dn", GetStr(r, "doc_no", string.Empty)),
                ("$gid", GetLong(r, "goods_id")),
                ("$gn", GetStr(r, "goods_name", string.Empty)),
                ("$bc", GetStr(r, "barcode", string.Empty)),
                ("$cq", GetInt(r, "change_qty", 0)),
                ("$cp", ToMoneyInt(r, "cost_price", 0m)),
                ("$ps", GetLong(r, "pre_stock", 0)),
                ("$as", GetLong(r, "after_stock", 0)),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("gms_stock_log"))
        {
            var ct = GetDateTimeIso(r, "create_time", nowIso);
            Insert(conn, tx,
                "INSERT INTO stock_log (id, goods_id, goods_name, goods_barcode, type, quantity, after_quantity, order_no, remark, creator, cost_price_snapshot, impact_amount, created_at_utc, updated_at_utc) VALUES ($id,$gid,$gn,$bc,$tp,$q,$aq,$on,$rm,$cr,$cps,$ia,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$gid", GetLong(r, "goods_id")),
                ("$gn", GetStr(r, "goods_name", string.Empty)),
                ("$bc", GetStr(r, "goods_barcode", string.Empty)),
                ("$tp", GetStr(r, "type", string.Empty)),
                ("$q", ToQtyInt(r, "quantity", 0m)),
                ("$aq", ToQtyInt(r, "after_quantity", 0m)),
                ("$on", GetStrNull(r, "order_no")),
                ("$rm", GetStrNull(r, "remark")),
                ("$cr", GetStr(r, "creator", "system")),
                ("$cps", ToMoneyInt(r, "cost_price_snapshot", 0m)),
                ("$ia", ToMoneyInt(r, "impact_amount", 0m)),
                ("$ct", ct),
                ("$ut", ct));
        }

        foreach (var r in Rows("gms_turnover_warning_snapshot"))
        {
            Insert(conn, tx,
                "INSERT INTO turnover_warning_snapshot (id, snapshot_date, replenish_count, dead_stock_count, top_replenish_goods, top_dead_stock_goods, created_at_utc) VALUES ($id,$sd,$rc,$dc,$tr,$td,$ct)",
                ("$id", GetLong(r, "id")),
                ("$sd", GetDateTimeIso(r, "snapshot_date", nowIso)),
                ("$rc", GetInt(r, "replenish_count", 0)),
                ("$dc", GetInt(r, "dead_stock_count", 0)),
                ("$tr", GetStr(r, "top_replenish_goods_json", "[]")),
                ("$td", GetStr(r, "top_dead_stock_goods_json", "[]")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 15. ums_member -> member_profile
        foreach (var r in Rows("ums_member"))
        {
            Insert(conn, tx,
                "INSERT INTO member_profile (id, code, name, type, phone, balance, coupon, province, city, district, address, consume_amount, consume_coupon, consume_times, cancel_times, remark, deleted, legacy_level_id, last_visit_time, merged_to_member_id, merged_time, create_by, create_time, update_by, update_time) VALUES ($id,$c,$n,$t,$p,$b,$cp,$pr,$ci,$di,$ad,$ca,$cc,$ctm,$cnm,$rm,$del,$llv,$lvt,$mtm,$mt,$cb,$ct,$ub,$ut)",
                ("$id", GetLong(r, "id")),
                ("$c", GetStr(r, "code", string.Empty)),
                ("$n", GetStr(r, "name", string.Empty)),
                ("$t", GetStr(r, "type", "MEMBER")),
                ("$p", GetStr(r, "phone", string.Empty)),
                ("$b", ToMoneyInt(r, "balance", 0m)),
                ("$cp", ToMoneyInt(r, "coupon", 0m)),
                ("$pr", GetStr(r, "province", string.Empty)),
                ("$ci", GetStr(r, "city", string.Empty)),
                ("$di", GetStr(r, "district", string.Empty)),
                ("$ad", GetStr(r, "address", string.Empty)),
                ("$ca", ToMoneyInt(r, "consume_amount", 0m)),
                ("$cc", ToMoneyInt(r, "consume_coupon", 0m)),
                ("$ctm", GetInt(r, "consume_times", 0)),
                ("$cnm", GetInt(r, "cancel_times", 0)),
                ("$rm", GetStr(r, "remark", string.Empty)),
                ("$del", GetBoolInt(r, "deleted", false)),
                ("$llv", GetLongNull(r, "level_id")),
                ("$lvt", GetDateTimeIsoNull(r, "last_visit_time")),
                ("$mtm", GetLongNull(r, "merged_to_member_id")),
                ("$mt", GetDateTimeIsoNull(r, "merged_time")),
                ("$cb", GetStr(r, "create_by", "system")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ub", GetStr(r, "update_by", "system")),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 16. ums_member_brand_level -> member_brand_level
        foreach (var r in Rows("ums_member_brand_level"))
        {
            Insert(conn, tx,
                "INSERT INTO member_brand_level (id, member_id, brand, level_code, create_time, update_time) VALUES ($id,$mid,$b,$lc,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$mid", GetLong(r, "member_id")),
                ("$b", GetStr(r, "brand", string.Empty)),
                ("$lc", GetStr(r, "level_code", string.Empty)),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 17. ums_member_log -> member_log
        foreach (var r in Rows("ums_member_log"))
        {
            Insert(conn, tx,
                "INSERT INTO member_log (id, member_id, member_name, member_phone, type, operate_type, amount, after_amount, real_amount, remark, create_by, create_time, order_no) VALUES ($id,$mid,$mn,$mp,$t,$ot,$am,$aa,$ra,$rm,$cb,$ct,$on)",
                ("$id", GetLong(r, "id")),
                ("$mid", GetLong(r, "member_id")),
                ("$mn", GetStr(r, "member_name", string.Empty)),
                ("$mp", GetStr(r, "member_phone", string.Empty)),
                ("$t", GetStr(r, "type", string.Empty)),
                ("$ot", GetStr(r, "operate_type", string.Empty)),
                ("$am", ToMoneyInt(r, "amount", 0m)),
                ("$aa", ToMoneyInt(r, "after_amount", 0m)),
                ("$ra", ToMoneyIntNull(r, "real_amount")),
                ("$rm", GetStrNull(r, "remark")),
                ("$cb", GetStr(r, "create_by", "system")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$on", GetStrNull(r, "order_no")));
        }

        // 18. ums_member_merge -> member_merge
        foreach (var r in Rows("ums_member_merge"))
        {
            Insert(conn, tx,
                "INSERT INTO member_merge (id, merge_no, source_member_id, target_member_id, reason, source_balance_before, target_balance_before, transferred_balance, transferred_unused_coupon_count, status, operator_name, create_time, complete_time) VALUES ($id,$mn,$sm,$tm,$rs,$sb,$tb,$trb,$tuc,$st,$op,$ct,$cpt)",
                ("$id", GetLong(r, "id")),
                ("$mn", GetStr(r, "merge_no", string.Empty)),
                ("$sm", GetLong(r, "source_member_id")),
                ("$tm", GetLong(r, "target_member_id")),
                ("$rs", GetStrNull(r, "reason")),
                ("$sb", ToMoneyInt(r, "source_balance_before", 0m)),
                ("$tb", ToMoneyInt(r, "target_balance_before", 0m)),
                ("$trb", ToMoneyInt(r, "transferred_balance", 0m)),
                ("$tuc", GetInt(r, "transferred_unused_coupon_count", 0)),
                ("$st", GetStr(r, "status", "COMPLETED")),
                ("$op", GetStr(r, "operator_name", "system")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$cpt", GetDateTimeIsoNull(r, "complete_time")));
        }

        // 19. ums_recharge_order -> recharge_order
        foreach (var r in Rows("ums_recharge_order"))
        {
            Insert(conn, tx,
                "INSERT INTO recharge_order (id, order_no, member_id, type, amount, gift_coupon, real_amount, status, remark, create_time) VALUES ($id,$on,$mid,$t,$am,$gc,$ra,$st,$rm,$ct)",
                ("$id", GetLong(r, "id")),
                ("$on", GetStr(r, "order_no", string.Empty)),
                ("$mid", GetLong(r, "member_id")),
                ("$t", GetStr(r, "type", "BALANCE")),
                ("$am", ToMoneyInt(r, "amount", 0m)),
                ("$gc", ToMoneyInt(r, "gift_coupon", 0m)),
                ("$ra", ToMoneyInt(r, "real_amount", 0m)),
                ("$st", GetStr(r, "status", "PAID")),
                ("$rm", GetStrNull(r, "remark")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 20. pos_coupon_rule -> coupon_rule & pos_member_coupon -> member_coupon
        foreach (var r in Rows("pos_coupon_rule"))
        {
            Insert(conn, tx,
                "INSERT INTO coupon_rule (id, name, threshold_amount, discount_amount, valid_days, enabled, remark, create_time, update_time) VALUES ($id,$n,$th,$di,0,$en,$rm,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$n", GetStr(r, "name", string.Empty)),
                ("$th", ToMoneyInt(r, "threshold_amount", 0m)),
                ("$di", ToMoneyInt(r, "discount_amount", 0m)),
                ("$en", GetBoolInt(r, "status", true)),
                ("$rm", GetStrNull(r, "remark")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("pos_member_coupon"))
        {
            Insert(conn, tx,
                "INSERT INTO member_coupon (id, member_id, rule_id, status, get_time, order_no, use_time, source_order_no) VALUES ($id,$mid,$rid,$st,$gt,$on,$ut,$son)",
                ("$id", GetLong(r, "id")),
                ("$mid", GetLong(r, "member_id")),
                ("$rid", GetLong(r, "rule_id")),
                ("$st", GetStr(r, "status", "UNUSED")),
                ("$gt", GetDateTimeIso(r, "get_time", nowIso)),
                ("$on", GetStrNull(r, "order_no")),
                ("$ut", GetDateTimeIsoNull(r, "use_time")),
                ("$son", GetStrNull(r, "source_order_no")));
        }

        // 21. 权益档位 / 金额包 / 三类权益及流水
        foreach (var r in Rows("ums_brand_benefit_tier"))
        {
            // DEF-037: 按源表 benefit_type 读取（缺省回退 TARGET），不硬编码覆盖 QUANTITY 档位
            var benefitType = GetStr(r, "benefit_type", "TARGET");
            if (string.IsNullOrWhiteSpace(benefitType)) benefitType = "TARGET";
            Insert(conn, tx,
                "INSERT INTO brand_benefit_tier (id, brand_id, benefit_type, name, target_quantity, target_amount, sale_price, upgrade_level_code, enabled, sort_order, remark, create_time, update_time) VALUES ($id,$bid,$bt,$n,$tq,$ta,$sp,$ulc,$en,$so,$rm,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$bid", GetLong(r, "brand_id", 0)),
                ("$bt", benefitType.Trim().ToUpperInvariant()),
                ("$n", GetStr(r, "tier_name", GetStr(r, "tier_code", string.Empty))),
                ("$tq", ToQtyInt(r, "target_quantity", 0m)),
                ("$ta", ToMoneyInt(r, "configured_amount", 0m)),
                ("$sp", ToMoneyInt(r, "sale_price", 0m)),
                ("$ulc", GetStrNull(r, "pricing_level_code")),
                ("$en", GetBoolInt(r, "enabled", true)),
                ("$so", GetInt(r, "sort_no", 0)),
                ("$rm", GetStrNull(r, "remark")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("ums_brand_amount_package"))
        {
            Insert(conn, tx,
                "INSERT INTO brand_amount_package (id, brand_id, name, face_amount, sale_price, enabled, sort_order, remark, create_time, update_time) VALUES ($id,$bid,$n,$fa,$sp,$en,$so,$rm,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$bid", GetLong(r, "brand_id", 0)),
                ("$n", GetStr(r, "package_name", GetStr(r, "package_code", string.Empty))),
                ("$fa", ToMoneyInt(r, "benefit_amount", 0m)),
                ("$sp", ToMoneyInt(r, "purchase_amount", 0m)),
                ("$en", GetBoolInt(r, "enabled", true)),
                ("$so", GetInt(r, "sort_no", 0)),
                ("$rm", GetStrNull(r, "remark")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        var qtyRightMemberById = new Dictionary<long, long>();
        var seenQtyRightReqNos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in Rows("ums_member_quantity_right"))
        {
            var id = GetLong(r, "id");
            var mid = GetLong(r, "member_id");
            var gid = GetLongNull(r, "goods_id");
            qtyRightMemberById[id] = mid;
            var gName = gid.HasValue && goodsNameById.TryGetValue(gid.Value, out var gn) ? gn : string.Empty;
            var rawReqNo = GetStrNullNonEmpty(r, "source_order_no") ?? GetStrNullNonEmpty(r, "create_request_no");
            // STAB-22: 同一笔寄存订单含多个商品明细时共享 source_order_no，追加 -R{id} 避免触犯 uk_member_qty_right_request_no
            var reqNo = rawReqNo is not null && !seenQtyRightReqNos.Add(rawReqNo)
                ? $"{rawReqNo}-R{id}"
                : rawReqNo;

            Insert(conn, tx,
                "INSERT INTO member_quantity_right (id, member_id, brand_id, tier_id, tier_name, goods_id, goods_name, total_qty, remaining_qty, sale_price, pay_amount, status, request_no, remark, operator_name, create_time, update_time) VALUES ($id,$mid,$bid,NULL,$tn,$gid,$gn,$tq,$rq,0,0,$st,$rn,NULL,$op,$ct,$ut)",
                ("$id", id),
                ("$mid", mid),
                ("$bid", GetLong(r, "brand_id", 0)),
                ("$tn", string.IsNullOrWhiteSpace(gName) ? "商品寄存" : gName),
                ("$gid", gid),
                ("$gn", gName),
                ("$tq", ToQtyInt(r, "granted_quantity", 0m)),
                ("$rq", ToQtyInt(r, "remaining_quantity", 0m)),
                ("$st", GetStr(r, "status", "ACTIVE")),
                ("$rn", reqNo),
                ("$op", GetStr(r, "create_by", "system")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("ums_member_quantity_right_log"))
        {
            var rid = GetLong(r, "right_id");
            qtyRightMemberById.TryGetValue(rid, out var mid);
            Insert(conn, tx,
                "INSERT INTO member_quantity_right_log (id, right_id, member_id, operate_type, delta_qty, after_qty, ref_no, operator_name, remark, create_time) VALUES ($id,$rid,$mid,$ot,$dq,$aq,$ref,$op,$rm,$ct)",
                ("$id", GetLong(r, "id")),
                ("$rid", rid),
                ("$mid", mid),
                ("$ot", GetStr(r, "action", "ADJUST")),
                ("$dq", ToQtyInt(r, "quantity_delta", 0m)),
                ("$aq", ToQtyInt(r, "after_quantity", 0m)),
                ("$ref", GetStrNull(r, "source_no") ?? GetStrNull(r, "request_no")),
                ("$op", GetStr(r, "operator_name", "system")),
                ("$rm", GetStrNull(r, "reason")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        var amtRightMemberById = new Dictionary<long, long>();
        foreach (var r in Rows("ums_member_amount_right"))
        {
            var id = GetLong(r, "id");
            var mid = GetLong(r, "member_id");
            amtRightMemberById[id] = mid;
            Insert(conn, tx,
                "INSERT INTO member_amount_right (id, member_id, brand_id, package_id, package_name, total_amount, remaining_amount, sale_price, pay_amount, status, request_no, remark, operator_name, payments_json, create_time, update_time) VALUES ($id,$mid,$bid,NULL,$pn,$ta,$ra,0,0,$st,$rn,NULL,$op,NULL,$ct,$ut)",
                ("$id", id),
                ("$mid", mid),
                ("$bid", GetLong(r, "brand_id", 0)),
                ("$pn", GetStr(r, "tier_name_snapshot", GetStr(r, "tier_code_snapshot", "金额权益包"))),
                ("$ta", ToMoneyInt(r, "granted_amount", 0m)),
                ("$ra", ToMoneyInt(r, "remaining_amount", 0m)),
                ("$st", GetStr(r, "status", "ACTIVE")),
                ("$rn", GetStrNull(r, "source_receipt_no") ?? GetStrNull(r, "create_request_no")),
                ("$op", GetStr(r, "create_by", "system")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("ums_member_amount_right_log"))
        {
            var rid = GetLong(r, "right_id");
            amtRightMemberById.TryGetValue(rid, out var mid);
            Insert(conn, tx,
                "INSERT INTO member_amount_right_log (id, right_id, member_id, operate_type, delta_amount, after_amount, ref_no, operator_name, remark, create_time) VALUES ($id,$rid,$mid,$ot,$da,$aa,$ref,$op,$rm,$ct)",
                ("$id", GetLong(r, "id")),
                ("$rid", rid),
                ("$mid", mid),
                ("$ot", GetStr(r, "action", "ADJUST")),
                ("$da", ToMoneyInt(r, "amount_delta", 0m)),
                ("$aa", ToMoneyInt(r, "after_amount", 0m)),
                ("$ref", GetStrNull(r, "source_no") ?? GetStrNull(r, "request_no")),
                ("$op", GetStr(r, "operator_name", "system")),
                ("$rm", GetStrNull(r, "reason")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        var targetPlanMemberById = new Dictionary<long, long>();
        foreach (var r in Rows("ums_member_target_plan"))
        {
            var id = GetLong(r, "id");
            var mid = GetLong(r, "member_id");
            targetPlanMemberById[id] = mid;
            Insert(conn, tx,
                "INSERT INTO member_target_plan (id, member_id, brand_id, tier_id, plan_name, target_amount, current_amount, upgrade_level_code, status, remark, operator_name, achieved_time, create_time, update_time) VALUES ($id,$mid,$bid,NULL,$pn,$ta,$ca,$ulc,$st,$rm,$op,$at,$ct,$ut)",
                ("$id", id),
                ("$mid", mid),
                ("$bid", GetLong(r, "brand_id", 0)),
                ("$pn", GetStr(r, "target_tier_name_snapshot", GetStr(r, "target_tier_code_snapshot", "目标升级计划"))),
                ("$ta", ToMoneyInt(r, "target_amount", 0m)),
                ("$ca", ToMoneyInt(r, "progress_amount", 0m)),
                ("$ulc", GetStr(r, "target_pricing_level_code_snapshot", GetStr(r, "target_tier_code_snapshot", string.Empty))),
                ("$st", GetStr(r, "status", "ACTIVE")),
                ("$rm", GetStrNull(r, "remark") ?? GetStrNull(r, "cancel_reason")),
                ("$op", GetStr(r, "create_by", "system")),
                ("$at", GetDateTimeIsoNull(r, "confirmed_time")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        foreach (var r in Rows("ums_member_target_progress_log"))
        {
            var pid = GetLong(r, "plan_id");
            targetPlanMemberById.TryGetValue(pid, out var mid);
            Insert(conn, tx,
                "INSERT INTO member_target_progress_log (id, plan_id, member_id, action, delta_amount, after_amount, ref_order_no, request_no, operator_name, remark, create_time) VALUES ($id,$pid,$mid,$act,$da,$aa,$ref,$req,$op,$rm,$ct)",
                ("$id", GetLong(r, "id")),
                ("$pid", pid),
                ("$mid", mid),
                ("$act", GetStr(r, "action", "SALE_CONTRIBUTION")),
                ("$da", ToMoneyInt(r, "amount_delta", 0m)),
                ("$aa", ToMoneyInt(r, "after_amount", 0m)),
                ("$ref", GetStrNull(r, "source_no")),
                ("$req", GetStrNull(r, "request_no")),
                ("$op", GetStr(r, "operator_name", "system")),
                ("$rm", GetStrNull(r, "reason")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 22. oms_order -> sales_order
        foreach (var r in Rows("oms_order"))
        {
            var ct = GetDateTimeIso(r, "create_time", nowIso);
            Insert(conn, tx,
                "INSERT INTO sales_order (id, order_no, request_no, member_id, member_name, vip, status, contact, province, city, district, address, cost_amount, total_amount, pay_amount, coupon_amount, final_sales_amount, use_voucher_amount, manual_discount_amount, retail_amount, member_amount, privilege_amount, actual_coupon_deduct, waived_coupon_amount, remark, refund_reason, payment_time, completion_time, create_by, create_time, update_time) VALUES ($id,$on,$rn,$mid,$mn,$vip,$st,$con,$pr,$ci,$di,$ad,$ca,$ta,$pa,$cpa,$fsa,$uva,$mda,$ra,$ma,$pra,$acd,$wca,$rm,NULL,$pt,$cpt,$cb,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$on", GetStr(r, "order_no", string.Empty)),
                ("$rn", GetStrNull(r, "request_no")),
                ("$mid", GetLong(r, "member_id", 0)),
                ("$mn", GetStr(r, "member", string.Empty)),
                ("$vip", GetBoolInt(r, "vip", false)),
                ("$st", GetStr(r, "status", "PAID")),
                ("$con", GetStrNull(r, "contact")),
                ("$pr", GetStrNull(r, "province")),
                ("$ci", GetStrNull(r, "city")),
                ("$di", GetStrNull(r, "district")),
                ("$ad", GetStrNull(r, "address")),
                ("$ca", ToMoneyInt(r, "cost_amount", 0m)),
                ("$ta", ToMoneyInt(r, "total_amount", 0m)),
                ("$pa", ToMoneyInt(r, "pay_amount", 0m)),
                ("$cpa", ToMoneyInt(r, "coupon_amount", 0m)),
                ("$fsa", ToMoneyInt(r, "final_sales_amount", 0m)),
                ("$uva", ToMoneyInt(r, "use_voucher_amount", 0m)),
                ("$mda", ToMoneyInt(r, "manual_discount_amount", 0m)),
                ("$ra", ToMoneyInt(r, "retail_amount", 0m)),
                ("$ma", ToMoneyInt(r, "member_amount", 0m)),
                ("$pra", ToMoneyInt(r, "privilege_amount", 0m)),
                ("$acd", ToMoneyInt(r, "actual_coupon_deduct", 0m)),
                ("$wca", ToMoneyInt(r, "waived_coupon_amount", 0m)),
                ("$rm", GetStrNull(r, "remark")),
                ("$pt", GetDateTimeIso(r, "payment_time", ct)),
                ("$cpt", GetDateTimeIsoNull(r, "completion_time")),
                ("$cb", GetStrNull(r, "create_by")),
                ("$ct", ct),
                ("$ut", GetDateTimeIsoNull(r, "update_time")));
        }

        // 23. oms_order_detail -> sales_order_item
        foreach (var r in Rows("oms_order_detail"))
        {
            Insert(conn, tx,
                "INSERT INTO sales_order_item (id, order_no, status, goods_id, brand_id, category_id, category_name, goods_barcode, goods_name, goods_price, quantity, sale_price, purchase_price, vip_price, coupon, return_quantity) VALUES ($id,$on,$st,$gid,$bid,$cid,$cn,$bc,$gn,$gp,$q,$sp,$pp,$vp,$cp,$rq)",
                ("$id", GetLong(r, "id")),
                ("$on", GetStr(r, "order_no", string.Empty)),
                ("$st", GetStrNull(r, "status")),
                ("$gid", GetLong(r, "goods_id")),
                ("$bid", GetLongNull(r, "brand_id")),
                ("$cid", GetLongNull(r, "category_id")),
                ("$cn", GetStrNull(r, "category_name")),
                ("$bc", GetStr(r, "goods_barcode", string.Empty)),
                ("$gn", GetStr(r, "goods_name", string.Empty)),
                ("$gp", ToMoneyInt(r, "goods_price", 0m)),
                ("$q", ToQtyInt(r, "quantity", 0m)),
                ("$sp", ToMoneyInt(r, "sale_price", 0m)),
                ("$pp", ToMoneyInt(r, "purchase_price", 0m)),
                ("$vp", ToMoneyInt(r, "vip_price", 0m)),
                ("$cp", ToMoneyInt(r, "coupon", 0m)),
                ("$rq", ToQtyInt(r, "return_quantity", 0m)));
        }

        // 24. oms_order_pay -> sales_order_pay
        foreach (var r in Rows("oms_order_pay"))
        {
            Insert(conn, tx,
                "INSERT INTO sales_order_pay (id, order_no, pay_method_code, pay_method_name, pay_tag, original_amount, net_amount, change_allocated, pay_amount, create_time) VALUES ($id,$on,$pmc,$pmn,$pt,$oa,$na,$ca,$pa,$ct)",
                ("$id", GetLong(r, "id")),
                ("$on", GetStr(r, "order_no", string.Empty)),
                ("$pmc", GetStr(r, "pay_method_code", "CASH")),
                ("$pmn", GetStr(r, "pay_method_name", "现金")),
                ("$pt", GetStrNull(r, "pay_tag")),
                ("$oa", ToMoneyInt(r, "original_amount", GetDec(r, "pay_amount", 0m))),
                ("$na", ToMoneyInt(r, "net_amount", GetDec(r, "pay_amount", 0m))),
                ("$ca", ToMoneyInt(r, "change_allocated", 0m)),
                ("$pa", ToMoneyInt(r, "pay_amount", 0m)),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 25. oms_order_log -> order_log
        foreach (var r in Rows("oms_order_log"))
        {
            Insert(conn, tx,
                "INSERT INTO order_log (id, order_id, description, create_by, create_time) VALUES ($id,$oid,$d,$cb,$ct)",
                ("$id", GetLong(r, "id")),
                ("$oid", GetLong(r, "order_id")),
                ("$d", GetStr(r, "description", string.Empty)),
                ("$cb", GetStrNull(r, "create_by")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
        }

        // 26. oms_refund_idempotent -> refund_idempotent
        var seenRefundIdem = new HashSet<(string, string)>();
        foreach (var r in Rows("oms_refund_idempotent"))
        {
            var reqId = GetStr(r, "req_id", string.Empty);
            var bizType = GetStr(r, "biz_type", string.Empty);
            if (seenRefundIdem.Add((reqId, bizType)))
            {
                Insert(conn, tx,
                    "INSERT INTO refund_idempotent (req_id, biz_type, create_time) VALUES ($req,$bt,$ct)",
                    ("$req", reqId), ("$bt", bizType), ("$ct", GetDateTimeIso(r, "create_time", nowIso)));
            }
        }

        // 27. trade_business_document_sequence -> document_sequence
        foreach (var r in Rows("trade_business_document_sequence"))
        {
            var seqVal = Math.Clamp(GetInt(r, "sequence_value", 1), 1, 9999);
            Insert(conn, tx,
                "INSERT INTO document_sequence (id, document_prefix, business_date, sequence_value, create_time, update_time) VALUES ($id,$dp,$bd,$sv,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$dp", GetStr(r, "document_prefix", "REQ")),
                ("$bd", GetStr(r, "business_date", "20260101")),
                ("$sv", seqVal),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        // 28. cloud_member_sync_outbox / _bootstrap / _config (强制 enabled=0 禁发保护！)
        foreach (var r in Rows("cloud_member_sync_outbox"))
        {
            Insert(conn, tx,
                "INSERT INTO cloud_member_sync_outbox (id, member_id, operation, snapshot_version, status, retry_count, next_retry_at, processing_at, last_error, sent_at, create_time, update_time) VALUES ($id,$mid,$op,$sv,$st,$rc,$nra,$pa,$le,$sa,$ct,$ut)",
                ("$id", GetLong(r, "id")),
                ("$mid", GetLong(r, "member_id")),
                ("$op", GetStr(r, "operation", "UPSERT")),
                ("$sv", GetLong(r, "snapshot_version", 1)),
                ("$st", GetStr(r, "status", "PENDING")),
                ("$rc", GetInt(r, "retry_count", 0)),
                ("$nra", GetDateTimeIso(r, "next_retry_at", nowIso)),
                ("$pa", GetDateTimeIsoNull(r, "processing_at")),
                ("$le", GetStrNull(r, "last_error")),
                ("$sa", GetDateTimeIsoNull(r, "sent_at")),
                ("$ct", GetDateTimeIso(r, "create_time", nowIso)),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        var bsRows = Rows("cloud_member_sync_bootstrap");
        if (bsRows.Count > 0)
        {
            var r = bsRows[0];
            Insert(conn, tx,
                "INSERT INTO cloud_member_sync_bootstrap (id, status, cursor_member_id, total_enqueued, started_at, completed_at, update_time) VALUES (1,$st,$cm,$te,$sa,$ca,$ut)",
                ("$st", GetStr(r, "status", "PENDING")),
                ("$cm", GetLong(r, "cursor_member_id", 0)),
                ("$te", GetLong(r, "total_enqueued", 0)),
                ("$sa", GetDateTimeIso(r, "started_at", nowIso)),
                ("$ca", GetDateTimeIsoNull(r, "completed_at")),
                ("$ut", GetDateTimeIso(r, "update_time", nowIso)));
        }

        var cfgRows = Rows("cloud_member_sync_config");
        if (cfgRows.Count > 0)
        {
            var r = cfgRows[0];
            var wasEnabled = GetBoolInt(r, "enabled", false) == 1;
            if (wasEnabled)
            {
                warnings.Add("旧版云同步配置原为启用状态，按迁移安全契约（4.1 #4）已强制置为关闭（enabled=false），请核对后再手动开启。");
            }

            var storeId = GetStr(r, "store_id", "store-01");
            if (string.IsNullOrWhiteSpace(storeId)) storeId = "store-01";
            Insert(conn, tx,
                "INSERT INTO cloud_member_sync_config (id, enabled, endpoint, store_id, signing_secret_base64, search_hmac_secret_base64, initial_backfill_batch_size, update_time) VALUES (1,0,$ep,$sid,$ss,$shs,$bs,$ut)",
                ("$ep", GetStrNull(r, "endpoint")),
                ("$sid", storeId),
                ("$ss", GetStrNull(r, "signing_secret_base64")),
                ("$shs", GetStrNull(r, "search_hmac_secret_base64")),
                ("$bs", Math.Clamp(GetInt(r, "initial_backfill_batch_size", 500), 1, 1000)),
                ("$ut", nowIso));
        }

        if (legacyBcryptCount > 0)
        {
            warnings.Add($"检测到 {legacyBcryptCount} 个旧版 BCrypt 密码账号（按 D-018 保留原哈希，首次使用前需由管理员重置密码）。");
        }

        return legacyBcryptCount;
    }

    private static async Task<(List<LegacyTableReconciliation> Tables, List<LegacyMetricReconciliation> Metrics)> ReconcileAsync(
        string stagingDbPath,
        Dictionary<string, List<Dictionary<string, string?>>> src,
        List<string> warnings,
        CancellationToken ct)
    {
        var tableRecs = new List<LegacyTableReconciliation>();
        var metricRecs = new List<LegacyMetricReconciliation>();

        await using var conn = new SqliteConnection($"Data Source={stagingDbPath};Pooling=False;");
        await conn.OpenAsync(ct);

        var directPairs = new (string Src, string Tgt, string Note)[]
        {
            ("sys_user", "app_user", "用户主档（保留原始主键）"),
            ("sys_role", "role", "角色主档"),
            ("sys_user_role_relation", "user_role", "用户角色关联"),
            ("sys_dict", "sys_dict", "系统字典主表"),
            ("sys_dict_detail", "sys_dict_detail", "系统字典明细"),
            ("sys_print_config", "print_config", "小票打印配置"),
            ("sys_brand_config", "brand_config", "品牌策略配置"),
            ("sys_strategy", "business_strategy", "经营策略配置"),
            ("gms_brand", "product_brand", "商品品牌档案"),
            ("gms_goods_category", "product_category", "商品分类树"),
            ("gms_goods", "product", "商品主档（金额×100/库存×1000）"),
            ("gms_goods_combo", "product_combo", "组合套餐子品"),
            ("pos_sku_level_price", "sku_level_price", "品牌会员等级价矩阵"),
            ("gms_inventory_doc", "inventory_doc", "库存单据主表"),
            ("gms_inventory_doc_item", "inventory_doc_item", "库存单据明细"),
            ("gms_stock_log", "stock_log", "库存变动流水"),
            ("gms_turnover_warning_snapshot", "turnover_warning_snapshot", "周转预警快照"),
            ("ums_member", "member_profile", "会员主档（保留雪花 ID）"),
            ("ums_member_brand_level", "member_brand_level", "会员品牌等级"),
            ("ums_member_log", "member_log", "会员资金/资产流水"),
            ("ums_member_merge", "member_merge", "会员合并审计"),
            ("ums_recharge_order", "recharge_order", "会员充值单"),
            ("pos_coupon_rule", "coupon_rule", "满减券规则"),
            ("pos_member_coupon", "member_coupon", "会员满减券明细"),
            ("ums_brand_benefit_tier", "brand_benefit_tier", "品牌权益档位"),
            ("ums_brand_amount_package", "brand_amount_package", "品牌金额权益包"),
            ("ums_member_quantity_right", "member_quantity_right", "商品寄存权益"),
            ("ums_member_quantity_right_log", "member_quantity_right_log", "商品寄存流水"),
            ("ums_member_amount_right", "member_amount_right", "品牌金额权益"),
            ("ums_member_amount_right_log", "member_amount_right_log", "品牌金额权益流水"),
            ("ums_member_target_plan", "member_target_plan", "会员升级目标计划"),
            ("ums_member_target_progress_log", "member_target_progress_log", "升级目标进度流水"),
            ("oms_order", "sales_order", "销售订单主表"),
            ("oms_order_detail", "sales_order_item", "销售订单明细"),
            ("oms_order_pay", "sales_order_pay", "销售订单支付明细"),
            ("oms_order_log", "order_log", "销售订单操作日志"),
            ("oms_refund_idempotent", "refund_idempotent", "退款防重幂等键"),
            ("trade_business_document_sequence", "document_sequence", "业务单号日序列"),
            ("cloud_member_sync_outbox", "cloud_member_sync_outbox", "云同步待发箱（保留版本基线）"),
            ("cloud_member_sync_bootstrap", "cloud_member_sync_bootstrap", "云同步回填检查点"),
            ("cloud_member_sync_config", "cloud_member_sync_config", "云同步本机配置（强制关闭防误发）")
        };

        var accountedSrc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sTbl, tTbl, note) in directPairs)
        {
            accountedSrc.Add(sTbl);
            var sCount = src.TryGetValue(sTbl, out var list) ? list.Count : 0L;
            var tCount = Convert.ToInt64(await ExecScalarAsync(conn, $"SELECT COUNT(*) FROM {tTbl};", ct));
            tableRecs.Add(new LegacyTableReconciliation(sTbl, tTbl, "直接迁移", sCount, tCount, sCount == tCount, note));
        }

        // 转换 / 排除表登记
        var excludedNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["flyway_schema_history"] = "仅用于识别源 Schema 版本，不入业务表",
            ["sys_tenant"] = "单店去租户（D-013），校验租户唯一后剥离",
            ["sys_permission"] = "权限目录由新版白名单映射至 role_permission",
            ["sys_role_permission_relation"] = "权限关系按 PermissionCatalog 映射至 role_permission",
            ["provinces"] = "旧版静态省市区表，新版地址存文本不依赖外键",
            ["gms_inventory_order"] = "D-024 遗留双轨库存表，新版统一用 inventory_doc",
            ["gms_inventory_order_detail"] = "D-024 遗留双轨库存明细表，新版统一用 inventory_doc_item",
            ["oms_daily_summary"] = "旧版日汇总缓存，新版由订单实时聚合",
            ["sys_app_signature"] = "旧版多租户/SaaS 签名表，单店移除",
            ["sys_username_reservation"] = "旧版多租户用户名保留表，单店移除"
        };

        foreach (var kv in src.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (accountedSrc.Contains(kv.Key)) continue;
            var note = excludedNotes.TryGetValue(kv.Key, out var n)
                ? n
                : (kv.Value.Count == 0 ? "旧版空表，无需迁移" : "已按契约登记排除/转换");
            tableRecs.Add(new LegacyTableReconciliation(kv.Key, "—", "排除/转换", kv.Value.Count, 0, true, note));
        }

        // 核心金额 / 数量零误差汇总核对
        decimal SrcSum(string table, string col, int scale)
        {
            if (!src.TryGetValue(table, out var rows) || rows.Count == 0) return 0m;
            decimal sum = 0m;
            foreach (var r in rows)
            {
                sum += PosMath.RoundHalfUp(GetDec(r, col, 0m), scale);
            }

            return sum;
        }

        async Task AddMetricAsync(string name, string srcTable, string srcCol, string tgtTable, string tgtCol, int scale)
        {
            var srcVal = SrcSum(srcTable, srcCol, scale);
            var raw = await ExecScalarAsync(conn, $"SELECT COALESCE(SUM({tgtCol}), 0) FROM {tgtTable};", ct);
            var fixedInt = Convert.ToInt64(raw);
            var tgtVal = PosMath.FromFixedInt(fixedInt, scale);
            var diff = srcVal - tgtVal;
            metricRecs.Add(new LegacyMetricReconciliation(name, srcVal, tgtVal, diff, diff == 0m));
        }

        await AddMetricAsync("会员总余额", "ums_member", "balance", "member_profile", "balance", PosMath.MoneyScale);
        await AddMetricAsync("会员总券额", "ums_member", "coupon", "member_profile", "coupon", PosMath.MoneyScale);
        await AddMetricAsync("商品总库存", "gms_goods", "stock", "product", "stock", PosMath.QuantityScale);
        await AddMetricAsync("订单总应收", "oms_order", "pay_amount", "sales_order", "pay_amount", PosMath.MoneyScale);
        await AddMetricAsync("订单总实付", "oms_order", "final_sales_amount", "sales_order", "final_sales_amount", PosMath.MoneyScale);
        await AddMetricAsync("订单明细总数量", "oms_order_detail", "quantity", "sales_order_item", "quantity", PosMath.QuantityScale);
        await AddMetricAsync("充值单总金额", "ums_recharge_order", "amount", "recharge_order", "amount", PosMath.MoneyScale);
        await AddMetricAsync("目标升级计划进度总额", "ums_member_target_plan", "progress_amount", "member_target_plan", "current_amount", PosMath.MoneyScale);
        await AddMetricAsync("金额权益剩余总额", "ums_member_amount_right", "remaining_amount", "member_amount_right", "remaining_amount", PosMath.MoneyScale);
        await AddMetricAsync("数量权益剩余总数", "ums_member_quantity_right", "remaining_quantity", "member_quantity_right", "remaining_qty", PosMath.QuantityScale);

        // 孤儿引用扫描告警（不阻断，但明确报告）
        var orphanOrderItems = Convert.ToInt64(await ExecScalarAsync(
            conn,
            "SELECT COUNT(*) FROM sales_order_item i LEFT JOIN sales_order o ON i.order_no = o.order_no WHERE o.id IS NULL;",
            ct));
        if (orphanOrderItems > 0)
        {
            warnings.Add($"孤儿引用提示：检测到 {orphanOrderItems} 条无主销售订单明细（已完整迁移保留）。");
        }

        return (tableRecs, metricRecs);
    }

    private static List<string> ValidateSingleTenantGuard(Dictionary<string, List<Dictionary<string, string?>>> sourceTables)
    {
        var businessTables = new[]
        {
            "ums_member", "gms_goods", "oms_order", "oms_order_detail", "ums_recharge_order",
            "gms_inventory_doc", "gms_stock_log", "sys_user"
        };

        var tenants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in businessTables)
        {
            if (!sourceTables.TryGetValue(table, out var rows)) continue;
            foreach (var r in rows)
            {
                if (r.TryGetValue("tenant_id", out var tid) && !string.IsNullOrWhiteSpace(tid))
                {
                    tenants.Add(tid.Trim());
                }
            }
        }

        if (tenants.Count > 1)
        {
            throw new BusinessException(
                BizErrorCode.ValidationFailed,
                $"单店去租户守卫拦截：检测到多个不同租户（{string.Join(", ", tenants.OrderBy(x => x))}），严禁自动合并导入。");
        }

        return tenants.OrderBy(x => x).ToList();
    }

    private static string DetectSchemaVersion(Dictionary<string, List<Dictionary<string, string?>>> sourceTables)
    {
        if (!sourceTables.TryGetValue("flyway_schema_history", out var rows) || rows.Count == 0)
        {
            return "未知";
        }

        var last = rows
            .Where(r => GetBoolInt(r, "success", true) == 1 && !string.IsNullOrWhiteSpace(GetStrNull(r, "version")))
            .OrderByDescending(r => GetInt(r, "installed_rank", 0))
            .FirstOrDefault();
        return last is null ? "未知" : $"V{GetStr(last, "version", "未知")}";
    }

    private static (bool Found, string AppVersion, string BackupTime) ReadManifest(string contentRoot)
    {
        var manifestPath = Path.Combine(contentRoot, "backup-manifest.json");
        if (!File.Exists(manifestPath))
        {
            return (false, "未知（兼容模式）", "未知");
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            var appName = root.TryGetProperty("appName", out var an) ? an.GetString() : null;
            if (!string.IsNullOrWhiteSpace(appName) && !string.Equals(appName, "MoneyPOS", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"备份归档 appName={appName} 不是有效的 MoneyPOS 旧版备份。");
            }

            var ver = root.TryGetProperty("appVersion", out var av) ? av.GetString() ?? "未知" : "未知";
            var bt = root.TryGetProperty("backupTime", out var btp) ? btp.GetString() ?? "未知" : "未知";
            return (true, ver, bt);
        }
        catch (BusinessException)
        {
            throw;
        }
        catch
        {
            return (false, "未知（Manifest 解析降级）", "未知");
        }
    }

    private static string FindSqlDumpFile(string contentRoot)
    {
        var preferred = Path.Combine(contentRoot, "money_pos.sql");
        if (File.Exists(preferred)) return preferred;

        var anySql = Directory.EnumerateFiles(contentRoot, "*.sql", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (anySql is null)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "旧版备份归档中未找到 money_pos.sql 文件。");
        }

        return anySql;
    }

    private static void ExtractZipSafely(string zipPath, string destDir)
    {
        var destFull = Path.GetFullPath(destDir);
        if (!destFull.EndsWith(Path.DirectorySeparatorChar))
        {
            destFull += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxZipEntries)
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "备份归档条目数量超出安全上限。");
        }

        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var targetPath = Path.GetFullPath(Path.Combine(destFull, normalized));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(BizErrorCode.BackupVerificationFailed, $"检测到非法 Zip Slip 路径穿越条目：{entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            using var srcStream = entry.Open();
            using var dstStream = File.Create(targetPath);
            var buffer = new byte[81920];
            int read;
            while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalBytes += read;
                if (totalBytes > MaxExtractedTotalBytes)
                {
                    throw new BusinessException(BizErrorCode.BackupVerificationFailed, "备份归档解压总大小超出安全上限（Zip Bomb 防护）。");
                }

                dstStream.Write(buffer, 0, read);
            }
        }
    }

    private static string ResolveContentRoot(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "money_pos.sql")) || File.Exists(Path.Combine(extractDir, "backup-manifest.json")))
        {
            return extractDir;
        }

        var subDirs = Directory.GetDirectories(extractDir);
        if (subDirs.Length == 1)
        {
            return subDirs[0];
        }

        return extractDir;
    }

    private static (int SrcCount, long SrcBytes, int TgtCount, long TgtBytes) CopyAssetsToStaging(string contentRoot, string stagingAssetsDir)
    {
        var srcAssets = Path.Combine(contentRoot, "assets");
        if (!Directory.Exists(srcAssets))
        {
            return (0, 0, 0, 0);
        }

        int srcCount = 0, tgtCount = 0;
        long srcBytes = 0, tgtBytes = 0;
        foreach (var file in Directory.EnumerateFiles(srcAssets, "*", SearchOption.AllDirectories))
        {
            var fi = new FileInfo(file);
            srcCount++;
            srcBytes += fi.Length;

            var rel = Path.GetRelativePath(srcAssets, file);
            var dest = Path.Combine(stagingAssetsDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);

            var tfi = new FileInfo(dest);
            tgtCount++;
            tgtBytes += tfi.Length;
        }

        return (srcCount, srcBytes, tgtCount, tgtBytes);
    }

    private static string BuildSummaryText(
        bool passed,
        bool switched,
        string appVersion,
        string schemaVersion,
        string backupTime,
        List<LegacyTableReconciliation> tables,
        List<LegacyMetricReconciliation> metrics,
        int assetsCount,
        long assetsBytes,
        int legacyBcryptUsers,
        long elapsedMs)
    {
        var direct = tables.Where(t => t.Category == "直接迁移").ToList();
        var totalMigratedRows = direct.Sum(t => t.TargetRowCount);
        var mode = switched ? "正式迁移并切换" : "试跑对账（干跑）";
        var verdict = passed ? "通过（逐表行数与核心金额/库存汇总 100% 零误差）" : "未通过（存在差异，已拦截）";
        return $"{mode}：{verdict} | 源版本：{appVersion} ({schemaVersion}) | 备份时间：{backupTime} | 直接迁移 {direct.Count} 表共 {totalMigratedRows} 行 | 核心指标 {metrics.Count(m => m.Matched)}/{metrics.Count} 零误差 | 媒体资产 {assetsCount} 个 ({assetsBytes:N0} B) | BCrypt账号 {legacyBcryptUsers} 个 | 耗时 {elapsedMs} ms";
    }

    private static string? MapLegacyPermissionCode(string code) => code switch
    {
        "user:list" => PermissionCatalog.UserView,
        "user:add" or "user:edit" or "user:del" => PermissionCatalog.UserEdit,
        "role:list" => PermissionCatalog.RoleView,
        "role:add" or "role:edit" or "role:del" => PermissionCatalog.RoleEdit,
        "gmsGoods:list" or "gmsBrand:list" or "gmsGoodsCategory:list" => PermissionCatalog.GoodsView,
        "gmsGoods:add" or "gmsGoods:edit" or "gmsGoods:del" => PermissionCatalog.GoodsEdit,
        "umsMember:list" => PermissionCatalog.MemberView,
        "umsMember:add" => PermissionCatalog.MemberAdd,
        "umsMember:edit" => PermissionCatalog.MemberEdit,
        "umsMember:del" => PermissionCatalog.MemberDelete,
        "pos:cashier" => PermissionCatalog.PosCashier,
        "omsOrder:list" => PermissionCatalog.OrderList,
        "omsOrder:return" => PermissionCatalog.OrderReturn,
        "omniaCloud:view" => PermissionCatalog.StoreView,
        "omniaCloud:manage" => PermissionCatalog.StoreEdit,
        _ => null
    };

    private static void Insert(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        cmd.ExecuteNonQuery();
    }

    private static async Task ExecNonQueryAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object?> ExecScalarAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static string GetStr(Dictionary<string, string?> row, string key, string fallback)
        => row.TryGetValue(key, out var v) && v is not null ? v : fallback;

    private static string? GetStrNull(Dictionary<string, string?> row, string key)
        => row.TryGetValue(key, out var v) && v is not null ? v : null;

    private static string? GetStrNullNonEmpty(Dictionary<string, string?> row, string key)
        => row.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private static long GetLong(Dictionary<string, string?> row, string key, long fallback = 0)
        => row.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static long? GetLongNull(Dictionary<string, string?> row, string key)
        => row.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int GetInt(Dictionary<string, string?> row, string key, int fallback = 0)
        => row.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static int GetBoolInt(Dictionary<string, string?> row, string key, bool fallback)
    {
        if (!row.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v))
        {
            return fallback ? 1 : 0;
        }

        if (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "b'1'")
        {
            return 1;
        }

        if (v == "0" || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase) || v == "b'0'")
        {
            return 0;
        }

        return fallback ? 1 : 0;
    }

    private static decimal GetDec(Dictionary<string, string?> row, string key, decimal fallback = 0m)
        => row.TryGetValue(key, out var v) && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static long ToMoneyInt(Dictionary<string, string?> row, string key, decimal fallback)
        => PosMath.ToFixedInt(GetDec(row, key, fallback), PosMath.MoneyScale);

    private static long? ToMoneyIntNull(Dictionary<string, string?> row, string key)
        => row.TryGetValue(key, out var v) && decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)
            ? PosMath.ToFixedInt(d, PosMath.MoneyScale)
            : null;

    private static long ToQtyInt(Dictionary<string, string?> row, string key, decimal fallback)
        => PosMath.ToFixedInt(GetDec(row, key, fallback), PosMath.QuantityScale);

    private static string GetDateTimeIso(Dictionary<string, string?> row, string key, string fallback)
        => GetDateTimeIsoNull(row, key) ?? fallback;

    private static string? GetDateTimeIsoNull(Dictionary<string, string?> row, string key)
    {
        if (!row.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v) || v.StartsWith("0000-00-00", StringComparison.Ordinal))
        {
            return null;
        }

        if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
        {
            return dt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        }

        return v;
    }

    private static string FormatUtcIso(DateTime utc)
        => utc.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        if (!Directory.Exists(sourceDir)) return;

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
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
            // ignore temp cleanup errors
        }
    }
}
