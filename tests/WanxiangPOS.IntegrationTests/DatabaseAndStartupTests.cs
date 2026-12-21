using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.System;
using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Infrastructure.DependencyInjection;
using WanxiangPOS.Infrastructure.Persistence;
using Xunit;

namespace WanxiangPOS.IntegrationTests;

public sealed class DatabaseAndStartupTests : IDisposable
{
    private readonly string _tempRoot;

    public DatabaseAndStartupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_integ_db_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Startup_InitializesWalAndFullSync_AndPreservesDataAcrossRestarts()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");

        long storeId;
        await using (var sp1 = BuildProvider(storage))
        {
            var startup = sp1.GetRequiredService<StartupRuntimeService>();
            var result = await startup.InitializeRuntimeAsync();

            Assert.True(result.WasStoreProfileBootstrapped);
            Assert.False(result.WasInterruptedRestoreRecovered);
            Assert.Equal("wal", result.DatabaseInit.JournalMode, ignoreCase: true);
            Assert.Equal(2, result.DatabaseInit.SynchronousMode);
            Assert.Equal("20261203083000_P3MemberCouponOrderRef", result.DatabaseInit.CurrentMigration);
            Assert.Equal("store-01", result.StoreProfile.StoreCode);
            storeId = result.StoreProfile.Id;

            var coordinator = sp1.GetRequiredService<IWriteCoordinator>();
            var sessionFactory = sp1.GetRequiredService<IPersistenceSessionFactory>();

            await coordinator.ExecuteWriteAsync(async ct =>
            {
                await using var session = await sessionFactory.CreateSessionAsync(ct);
                await session.BeginTransactionAsync(ct);
                var profile = await session.GetPrimaryStoreProfileAsync(ct);
                Assert.NotNull(profile);
                profile!.UpdateProfile("万象测试总店", 250.345m, 12.3456m, DateTime.UtcNow);
                await session.SaveChangesAsync(ct);
                await session.CommitAsync(ct);
            });
        }

        // 重启后重新建立 DI 与连接池，校验已有数据不被重置且定点整数准确落盘
        await using (var sp2 = BuildProvider(storage))
        {
            var startup2 = sp2.GetRequiredService<StartupRuntimeService>();
            var result2 = await startup2.InitializeRuntimeAsync();

            Assert.False(result2.WasStoreProfileBootstrapped);
            Assert.Equal("万象测试总店", result2.StoreProfile.StoreName);
            Assert.Equal(250.35m, result2.StoreProfile.CashFloatAmount);
            Assert.Equal(12.346m, result2.StoreProfile.DefaultLowStockThreshold);
            Assert.Equal(storeId, result2.StoreProfile.Id);

            // 直接检查 SQLite 底层定点整数存储（金额 scale=2，数量 scale=3）
            var factory = sp2.GetRequiredService<IDbContextFactory<WanxiangDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT cash_float_amount, default_low_stock_threshold FROM store_profile WHERE id = $id;";
            var param = cmd.CreateParameter();
            param.ParameterName = "$id";
            param.Value = storeId;
            cmd.Parameters.Add(param);

            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(25035L, reader.GetInt64(0));
            Assert.Equal(12346L, reader.GetInt64(1));
        }

        var logFiles = Directory.GetFiles(storage.LogsDirectory, "wanxiang-*.log");
        Assert.NotEmpty(logFiles);
    }

    [Fact]
    public async Task WriteCoordinator_AndAtomicConditionalUpdate_PreventNegativeBalanceAndBusyFailures()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        await using var sp = BuildProvider(storage);

        var startup = sp.GetRequiredService<StartupRuntimeService>();
        var summary = await startup.InitializeRuntimeAsync();
        var storeId = summary.StoreProfile.Id;

        var coordinator = sp.GetRequiredService<IWriteCoordinator>();
        var sessionFactory = sp.GetRequiredService<IPersistenceSessionFactory>();

        // 并发充值 10 次，每次 +10.00
        var tasks = Enumerable.Range(0, 10).Select(_ => coordinator.ExecuteWriteAsync(async ct =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(ct);
            await session.BeginTransactionAsync(ct);
            var affected = await session.AdjustCashFloatAtomicallyAsync(storeId, 10.00m, ct);
            await session.CommitAsync(ct);
            return affected;
        }));
        var results = await Task.WhenAll(tasks);
        Assert.All(results, rows => Assert.Equal(1, rows));

        // 扣减超过余额的金额（-150.00）应被原子条件拦截，affected == 0
        var denied = await coordinator.ExecuteWriteAsync(async ct =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(ct);
            var affected = await session.AdjustCashFloatAtomicallyAsync(storeId, -150.00m, ct);
            return affected;
        });
        Assert.Equal(0, denied);

        await using var verifySession = await sessionFactory.CreateSessionAsync();
        var finalProfile = await verifySession.GetPrimaryStoreProfileAsync();
        Assert.NotNull(finalProfile);
        Assert.Equal(100.00m, finalProfile!.CashFloatAmount);
    }

    [Fact]
    public async Task DatabaseInitializer_CreatesPreMigrationBackup_WhenExistingDbHasPendingMigrations()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        storage.EnsureDirectoriesExist();

        // 构造一个已存在但未迁移 __EFMigrationsHistory 的旧表场景（空数据库文件）
        await using (var seedConn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await seedConn.OpenAsync();
            await using var cmd = seedConn.CreateCommand();
            cmd.CommandText = "CREATE TABLE legacy_marker (id INTEGER PRIMARY KEY);";
            await cmd.ExecuteNonQueryAsync();
        }

        await using var sp = BuildProvider(storage);
        var initializer = sp.GetRequiredService<IDatabaseInitializer>();
        var initResult = await initializer.InitializeAsync();

        Assert.True(initResult.WasExistingDatabaseMigrated);
        Assert.False(string.IsNullOrWhiteSpace(initResult.PreMigrationBackupPath));
        Assert.True(File.Exists(initResult.PreMigrationBackupPath));
    }

    [Fact]
    public async Task DatabaseInitializer_HaltsSafelyWithMigrationFailed_WhenSchemaConflictsWithMigration()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        storage.EnsureDirectoriesExist();

        // 预先制造同名冲突表导致 InitialCreate CREATE TABLE 失败
        await using (var conflictConn = new SqliteConnection($"Data Source={storage.DatabasePath};Pooling=False;"))
        {
            await conflictConn.OpenAsync();
            await using var cmd = conflictConn.CreateCommand();
            cmd.CommandText = "CREATE TABLE store_profile (id INTEGER PRIMARY KEY);";
            await cmd.ExecuteNonQueryAsync();
        }

        await using var sp = BuildProvider(storage);
        var startup = sp.GetRequiredService<StartupRuntimeService>();

        var ex = await Assert.ThrowsAsync<BusinessException>(() => startup.InitializeRuntimeAsync());
        Assert.Equal(BizErrorCode.MigrationFailed, ex.ErrorCode);
    }

    private static ServiceProvider BuildProvider(WanxiangStorageOptions storage)
    {
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // best effort
            }
        }
    }
}
