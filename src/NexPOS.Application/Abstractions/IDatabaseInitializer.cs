namespace NexPOS.Application.Abstractions;

public sealed record DatabaseInitResult(
    string DatabasePath,
    string JournalMode,
    int SynchronousMode,
    IReadOnlyList<string> AppliedMigrations,
    string CurrentMigration,
    bool WasExistingDatabaseMigrated,
    string? PreMigrationBackupPath);

/// <summary>
/// 数据库启动初始化契约：创建/迁移前安全快照、执行标准 EF Core Migrations、校验 WAL 与 synchronous=FULL。
/// </summary>
public interface IDatabaseInitializer
{
    Task<DatabaseInitResult> InitializeAsync(CancellationToken ct = default);
}
