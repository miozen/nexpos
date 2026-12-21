using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.System;
using WanxiangPOS.Infrastructure.Backup;
using WanxiangPOS.Infrastructure.DependencyInjection;
using WanxiangPOS.Infrastructure.Persistence;
using Xunit;

namespace WanxiangPOS.IntegrationTests;

public sealed class BackupAndRestoreTests : IDisposable
{
    private readonly string _tempRoot;

    public BackupAndRestoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_integ_bak_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task BackupAndRestore_RoundTripsDatabaseAndAssets_WithManifestAndSha256()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        await using var sp = BuildProvider(storage);

        var startup = sp.GetRequiredService<StartupRuntimeService>();
        await startup.InitializeRuntimeAsync();

        // 写入初始门店与资产图片
        var coordinator = sp.GetRequiredService<IWriteCoordinator>();
        var sessionFactory = sp.GetRequiredService<IPersistenceSessionFactory>();
        await coordinator.ExecuteWriteAsync(async ct =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(ct);
            await session.BeginTransactionAsync(ct);
            var profile = await session.GetPrimaryStoreProfileAsync(ct);
            profile!.UpdateProfile("备份前门店", 88.88m, 2.500m, DateTime.UtcNow);
            await session.SaveChangesAsync(ct);
            await session.CommitAsync(ct);
        });

        var logoPath = Path.Combine(storage.AssetsDirectory, "logo.png");
        await File.WriteAllTextAsync(logoPath, "ORIGINAL-ASSET-CONTENT");

        var backupService = sp.GetRequiredService<IBackupService>();
        var created = await backupService.CreateBackupAsync();

        Assert.True(File.Exists(created.ArchivePath));
        Assert.Contains("WanxiangPOS_Backup_", Path.GetFileName(created.ArchivePath));
        Assert.Equal("WanxiangPOS", created.Manifest.AppName);
        Assert.Equal("20261203083000_P3MemberCouponOrderRef", created.Manifest.DbMigrationVersion);
        Assert.Contains(created.Manifest.Files, f => f.RelativePath == "wanxiang.db");
        Assert.Contains(created.Manifest.Files, f => f.RelativePath == "assets/logo.png");

        var verify = await backupService.VerifyBackupAsync(created.ArchivePath);
        Assert.True(verify.IsValid, verify.FailureReason);

        // 篡改现库和资产目录
        await coordinator.ExecuteWriteAsync(async ct =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(ct);
            await session.BeginTransactionAsync(ct);
            var profile = await session.GetPrimaryStoreProfileAsync(ct);
            profile!.UpdateProfile("被修改门店", 1.00m, 99.000m, DateTime.UtcNow);
            await session.SaveChangesAsync(ct);
            await session.CommitAsync(ct);
        });
        await File.WriteAllTextAsync(logoPath, "MODIFIED-ASSET");
        await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "extra.png"), "EXTRA");

        // 执行恢复
        var restored = await backupService.RestoreBackupAsync(created.ArchivePath);
        Assert.True(restored.Succeeded, restored.FailureReason);
        Assert.False(restored.RolledBackOnFailure);
        Assert.True(File.Exists(restored.PreRestoreBackupPath));

        await using var verifySession = await sessionFactory.CreateSessionAsync();
        var afterRestoreProfile = await verifySession.GetPrimaryStoreProfileAsync();
        Assert.Equal("备份前门店", afterRestoreProfile!.StoreName);
        Assert.Equal(88.88m, afterRestoreProfile.CashFloatAmount);
        Assert.Equal("ORIGINAL-ASSET-CONTENT", await File.ReadAllTextAsync(logoPath));
        Assert.False(File.Exists(Path.Combine(storage.AssetsDirectory, "extra.png")));
    }

    [Fact]
    public async Task VerifyBackup_RejectsTamperedChecksumAndZipSlipTraversal()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        await using var sp = BuildProvider(storage);

        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "item.txt"), "CLEAN");

        var backupService = sp.GetRequiredService<IBackupService>();
        var created = await backupService.CreateBackupAsync();

        // 1) 构造等长度但内容篡改的 ZIP（触发 SHA-256 校验失败）
        var tamperedZip = Path.Combine(storage.BackupDirectory, "tampered.zip");
        File.Copy(created.ArchivePath, tamperedZip, overwrite: true);
        using (var archive = ZipFile.Open(tamperedZip, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("assets/item.txt");
            Assert.NotNull(entry);
            entry!.Delete();
            var replacement = archive.CreateEntry("assets/item.txt");
            await using var writer = new StreamWriter(replacement.Open());
            await writer.WriteAsync("DIRTY");
        }

        var tamperedResult = await backupService.VerifyBackupAsync(tamperedZip);
        Assert.False(tamperedResult.IsValid);
        Assert.Contains("SHA-256", tamperedResult.FailureReason ?? string.Empty);

        // 2) 构造 Zip Slip 路径穿越 ZIP
        var slipZip = Path.Combine(storage.BackupDirectory, "zipslip.zip");
        using (var archive = ZipFile.Open(slipZip, ZipArchiveMode.Create))
        {
            var badEntry = archive.CreateEntry("../../escape.txt");
            await using var writer = new StreamWriter(badEntry.Open());
            await writer.WriteAsync("evil");
        }

        var slipResult = await backupService.VerifyBackupAsync(slipZip);
        Assert.False(slipResult.IsValid);
        Assert.Contains("路径穿越", slipResult.FailureReason ?? string.Empty);
        Assert.False(File.Exists(Path.Combine(_tempRoot, "escape.txt")));
    }

    [Fact]
    public async Task RestoreBackup_RollsBackBothDatabaseAndAssets_WhenInterruptedMidSwap()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        await using var sp = BuildProvider(storage);

        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var coordinator = sp.GetRequiredService<IWriteCoordinator>();
        var sessionFactory = sp.GetRequiredService<IPersistenceSessionFactory>();

        // 状态 A（备份快照目标）
        await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "pic.txt"), "VERSION-A");
        var backupA = await sp.GetRequiredService<IBackupService>().CreateBackupAsync();

        // 状态 B（当前线上状态）
        await coordinator.ExecuteWriteAsync(async ct =>
        {
            await using var session = await sessionFactory.CreateSessionAsync(ct);
            await session.BeginTransactionAsync(ct);
            var profile = await session.GetPrimaryStoreProfileAsync(ct);
            profile!.UpdateProfile("当前线上门店B", 500.00m, 10.000m, DateTime.UtcNow);
            await session.SaveChangesAsync(ct);
            await session.CommitAsync(ct);
        });
        await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "pic.txt"), "VERSION-B");

        // 注入钩子：在 DB 替换完毕、assets 替换之前抛出异常模拟多文件替换失败
        var faultyBackupService = new BackupService(
            storage,
            coordinator,
            sp.GetRequiredService<ILogger<BackupService>>(),
            beforeAssetsSwapHook: () => throw new IOException("模拟 DB 与 assets 替换之间发生磁盘故障"));

        var restoreResult = await faultyBackupService.RestoreBackupAsync(backupA.ArchivePath);

        Assert.False(restoreResult.Succeeded);
        Assert.True(restoreResult.RolledBackOnFailure);
        Assert.False(File.Exists(storage.RestoreStateMarkerPath));

        // 确认 DB 与 assets 均已安全回退到状态 B
        await using var verifySession = await sessionFactory.CreateSessionAsync();
        var currentProfile = await verifySession.GetPrimaryStoreProfileAsync();
        Assert.Equal("当前线上门店B", currentProfile!.StoreName);
        Assert.Equal(500.00m, currentProfile.CashFloatAmount);
        Assert.Equal("VERSION-B", await File.ReadAllTextAsync(Path.Combine(storage.AssetsDirectory, "pic.txt")));
    }

    [Fact]
    public async Task StartupRuntime_RecoversFromInterruptedRestoreMarker_OnNextBoot()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        await using (var sp1 = BuildProvider(storage))
        {
            await sp1.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
            var coordinator = sp1.GetRequiredService<IWriteCoordinator>();
            var sessionFactory = sp1.GetRequiredService<IPersistenceSessionFactory>();

            await coordinator.ExecuteWriteAsync(async ct =>
            {
                await using var session = await sessionFactory.CreateSessionAsync(ct);
                await session.BeginTransactionAsync(ct);
                var profile = await session.GetPrimaryStoreProfileAsync(ct);
                profile!.UpdateProfile("掉电前健康门店", 321.00m, 8.000m, DateTime.UtcNow);
                await session.SaveChangesAsync(ct);
                await session.CommitAsync(ct);
            });
            await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "photo.txt"), "HEALTHY-ASSET");

            var preRestore = await sp1.GetRequiredService<IBackupService>().CreateBackupAsync(kind: "PreRestore");

            // 模拟强杀/掉电场景：库和资产处于部分损坏态，且遗留了 InProgress 状态标记
            SqliteConnection.ClearAllPools();
            await File.WriteAllTextAsync(storage.DatabasePath, "CORRUPTED-HALF-SWAPPED-DB");
            await File.WriteAllTextAsync(Path.Combine(storage.AssetsDirectory, "photo.txt"), "PARTIAL-ASSET");
            await File.WriteAllTextAsync(
                storage.RestoreStateMarkerPath,
                JsonSerializer.Serialize(new
                {
                    State = "InProgress",
                    StartedAtUtc = DateTime.UtcNow,
                    SourceArchivePath = "simulated.zip",
                    PreRestoreBackupPath = preRestore.ArchivePath
                }));
        }

        // 重启后 StartupRuntimeService 自动检测并恢复 PreRestore
        await using var sp2 = BuildProvider(storage);
        var summary = await sp2.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        Assert.True(summary.WasInterruptedRestoreRecovered);
        Assert.False(File.Exists(storage.RestoreStateMarkerPath));
        Assert.Equal("掉电前健康门店", summary.StoreProfile.StoreName);
        Assert.Equal(321.00m, summary.StoreProfile.CashFloatAmount);
        Assert.Equal("HEALTHY-ASSET", await File.ReadAllTextAsync(Path.Combine(storage.AssetsDirectory, "photo.txt")));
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
