using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 数据库启动初始化与安全升级保护器：
/// 1) 既有库存在待执行迁移时先创建 PreMigration 热备；
/// 2) 执行标准 EF Core Migrations，任一失败立即中止启动；
/// 3) 显式设置并核验 journal_mode=wal 与 synchronous=FULL(2)。
/// </summary>
public sealed class DatabaseInitializer : IDatabaseInitializer
{
    private readonly WanxiangStorageOptions _storage;
    private readonly IDbContextFactory<WanxiangDbContext> _dbContextFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly IBackupService _backupService;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(
        WanxiangStorageOptions storage,
        IDbContextFactory<WanxiangDbContext> dbContextFactory,
        IWriteCoordinator writeCoordinator,
        IBackupService backupService,
        ILogger<DatabaseInitializer> logger)
    {
        _storage = storage;
        _dbContextFactory = dbContextFactory;
        _writeCoordinator = writeCoordinator;
        _backupService = backupService;
        _logger = logger;
    }

    public async Task<DatabaseInitResult> InitializeAsync(CancellationToken ct = default)
    {
        _storage.EnsureDirectoriesExist();

        var dbExistedBefore = File.Exists(_storage.DatabasePath) && new FileInfo(_storage.DatabasePath).Length > 0;
        List<string> pendingBefore;
        await using (var probeDb = await _dbContextFactory.CreateDbContextAsync(ct))
        {
            pendingBefore = (await probeDb.Database.GetPendingMigrationsAsync(ct)).ToList();
        }

        string? preMigrationBackupPath = null;
        if (dbExistedBefore && pendingBefore.Count > 0)
        {
            _logger.LogInformation("检测到既有数据库存在 {Count} 个待执行迁移，先执行迁移前热备...", pendingBefore.Count);
            var backup = await _backupService.CreateBackupAsync(kind: "PreMigration", ct: ct);
            preMigrationBackupPath = backup.ArchivePath;
        }

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(token);

            try
            {
                await db.Database.MigrateAsync(token);
            }
            catch (Exception ex) when (ex is not BusinessException)
            {
                _logger.LogCritical(ex, "数据库迁移失败，为防止数据损坏，系统中止启动。Database={Path}", _storage.DatabasePath);
                throw new BusinessException(
                    BizErrorCode.MigrationFailed,
                    $"数据库架构迁移失败，已阻止系统继续启动：{ex.Message}",
                    ex);
            }

            var (journalMode, synchronousMode, foreignKeys) = await VerifyPragmasAsync(db, token);
            if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(
                    BizErrorCode.DatabaseInitFailed,
                    $"SQLite WAL 模式核验失败，实际 journal_mode={journalMode}。");
            }

            if (synchronousMode != 2)
            {
                throw new BusinessException(
                    BizErrorCode.DatabaseInitFailed,
                    $"SQLite synchronous=FULL 核验失败，实际 synchronous={synchronousMode}（期望 2）。");
            }

            if (foreignKeys != 1)
            {
                throw new BusinessException(
                    BizErrorCode.DatabaseInitFailed,
                    $"SQLite foreign_keys=ON 核验失败，实际 foreign_keys={foreignKeys}。");
            }

            var applied = (await db.Database.GetAppliedMigrationsAsync(token)).ToList();
            var current = applied.LastOrDefault() ?? "none";

            return new DatabaseInitResult(
                DatabasePath: _storage.DatabasePath,
                JournalMode: journalMode,
                SynchronousMode: synchronousMode,
                AppliedMigrations: applied,
                CurrentMigration: current,
                WasExistingDatabaseMigrated: dbExistedBefore && pendingBefore.Count > 0,
                PreMigrationBackupPath: preMigrationBackupPath);
        }, ct);
    }

    private static async Task<(string JournalMode, int SynchronousMode, int ForeignKeys)> VerifyPragmasAsync(
        WanxiangDbContext db,
        CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open)
        {
            await conn.OpenAsync(ct);
        }

        await using var setCmd = conn.CreateCommand();
        setCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON;";
        await setCmd.ExecuteNonQueryAsync(ct);

        var journalMode = await ExecuteScalarStringAsync(conn, "PRAGMA journal_mode;", ct);
        var synchronous = await ExecuteScalarIntAsync(conn, "PRAGMA synchronous;", ct);
        var foreignKeys = await ExecuteScalarIntAsync(conn, "PRAGMA foreign_keys;", ct);
        return (journalMode, synchronous, foreignKeys);
    }

    private static async Task<string> ExecuteScalarStringAsync(System.Data.Common.DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var val = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToString(val)?.Trim() ?? string.Empty;
    }

    private static async Task<int> ExecuteScalarIntAsync(System.Data.Common.DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var val = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(val);
    }
}
