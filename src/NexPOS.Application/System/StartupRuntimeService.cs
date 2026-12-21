using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

public sealed record StartupRuntimeSummary(
    DatabaseInitResult DatabaseInit,
    StoreProfile StoreProfile,
    bool WasInterruptedRestoreRecovered,
    bool WasStoreProfileBootstrapped,
    SystemBootstrapSummary IdentityBootstrap);

/// <summary>
/// 桌面端启动初始化编排：先检查异常恢复状态 -> 执行库初始化/迁移与 WAL+FULL 核验 -> 幂等初始化默认门店档案。
/// </summary>
public sealed class StartupRuntimeService
{
    private readonly WanxiangStorageOptions _storage;
    private readonly IBackupService _backupService;
    private readonly IDatabaseInitializer _databaseInitializer;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly SystemBootstrapService _systemBootstrapService;
    private readonly ILogger<StartupRuntimeService> _logger;

    public StartupRuntimeService(
        WanxiangStorageOptions storage,
        IBackupService backupService,
        IDatabaseInitializer databaseInitializer,
        IWriteCoordinator writeCoordinator,
        IPersistenceSessionFactory sessionFactory,
        SystemBootstrapService systemBootstrapService,
        ILogger<StartupRuntimeService> logger)
    {
        _storage = storage;
        _backupService = backupService;
        _databaseInitializer = databaseInitializer;
        _writeCoordinator = writeCoordinator;
        _sessionFactory = sessionFactory;
        _systemBootstrapService = systemBootstrapService;
        _logger = logger;
    }

    public async Task<StartupRuntimeSummary> InitializeRuntimeAsync(CancellationToken ct = default)
    {
        _storage.EnsureDirectoriesExist();

        var recovered = await _backupService.TryRecoverInterruptedRestoreAsync(ct);
        if (recovered)
        {
            _logger.LogWarning("检测到上次恢复未正常完成，已自动从 PreRestore 回退点安全恢复数据。");
        }

        var dbInit = await _databaseInitializer.InitializeAsync(ct);

        var (profile, bootstrapped) = await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var existing = await session.GetPrimaryStoreProfileAsync(token);
                if (existing is not null)
                {
                    await session.CommitAsync(token);
                    return (existing, false);
                }

                var created = StoreProfile.CreateDefault(DateTime.UtcNow);
                await session.AddStoreProfileAsync(created, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                return (created, true);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);

        var identityBootstrap = await _systemBootstrapService.InitializeIdentityAsync(ct);

        _logger.LogInformation(
            "万象收银运行底座初始化完成。Store={StoreName}({StoreCode}), Migration={Migration}, JournalMode={JournalMode}, Synchronous={Sync}, Bootstrapped={Bootstrapped}, AdminUserCreated={AdminUserCreated}",
            profile.StoreName,
            profile.StoreCode,
            dbInit.CurrentMigration,
            dbInit.JournalMode,
            dbInit.SynchronousMode,
            bootstrapped,
            identityBootstrap.AdminUserCreated);

        return new StartupRuntimeSummary(dbInit, profile, recovered, bootstrapped, identityBootstrap);
    }
}
