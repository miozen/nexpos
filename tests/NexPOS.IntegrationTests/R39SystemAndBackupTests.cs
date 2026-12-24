using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class R39SystemAndBackupTests : IDisposable
{
    private readonly string _tempRoot;

    public R39SystemAndBackupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r39_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task StrategyAlgorithmParams_Persist_AndDriveFinanceAnalytics()
    {
        await using var sp = await InitAsync();
        var storeCfg = sp.GetRequiredService<StoreConfigService>();
        var finance = sp.GetRequiredService<FinanceAnalyticsService>();

        // 默认 7 项算法参数核验
        var initial = await storeCfg.GetStoreSettingsAsync();
        Assert.Equal(1.0m, initial.Strategy.TrafficOrderThreshold);
        Assert.Equal(50.0m, initial.Strategy.TrafficValueThreshold);
        Assert.Equal(3, initial.Strategy.TurnoverLeadTime);
        Assert.Equal(14, initial.Strategy.TurnoverTargetDays);
        Assert.Equal(60, initial.Strategy.DeadStockDays);
        Assert.Equal(180, initial.Strategy.WeeklyAnalysisDays);
        Assert.Equal(365, initial.Strategy.MonthlyAnalysisDays);

        // 修改 7 项参数：将客流闲时阈值设为 0，使 09:00-21:00 不再被判为 OUT
        await storeCfg.UpdateBusinessStrategyAsync(new UpdateBusinessStrategyRequest(
            LowStockAlertEnabled: true,
            DailyBackupTime: "22:30",
            SnapshotRefreshMinutes: 10,
            CloudSyncEnabled: false,
            TrafficOrderThreshold: 0m,
            TrafficValueThreshold: 0m,
            TurnoverLeadTime: 5,
            TurnoverTargetDays: 21,
            DeadStockDays: 90,
            WeeklyAnalysisDays: 90,
            MonthlyAnalysisDays: 180));

        var updated = await storeCfg.GetStoreSettingsAsync();
        Assert.Equal("22:30", updated.Strategy.DailyBackupTime);
        Assert.Equal(0m, updated.Strategy.TrafficOrderThreshold);
        Assert.Equal(0m, updated.Strategy.TrafficValueThreshold);
        Assert.Equal(5, updated.Strategy.TurnoverLeadTime);
        Assert.Equal(21, updated.Strategy.TurnoverTargetDays);
        Assert.Equal(90, updated.Strategy.DeadStockDays);
        Assert.Equal(90, updated.Strategy.WeeklyAnalysisDays);
        Assert.Equal(180, updated.Strategy.MonthlyAnalysisDays);

        // 联动核验：当阈值设为 0 时，所有 24 小时均为 STAY
        var traffic = await finance.GetTrafficAnalysisAsync(null);
        Assert.All(traffic, b => Assert.Equal("STAY", b.Suggestion));
    }

    [Fact]
    public async Task BackupOperationService_Lists_Verifies_Exports_AndRestoresSafely()
    {
        await using var sp = await InitAsync();
        var backupOp = sp.GetRequiredService<BackupOperationService>();

        var created = await backupOp.CreateManualBackupAsync();
        Assert.True(File.Exists(created.ArchivePath));
        Assert.Equal("WanxiangPOS", created.Manifest.AppName);

        var list = backupOp.ListLocalBackups();
        Assert.Contains(list, x => string.Equals(x.FullPath, created.ArchivePath, StringComparison.OrdinalIgnoreCase));

        var verify = await backupOp.VerifyBackupAsync(created.ArchivePath);
        Assert.True(verify.IsValid);
        Assert.NotNull(verify.Manifest);

        var exportPath = Path.Combine(_tempRoot, "exported", "copy.zip");
        await backupOp.ExportBackupCopyAsync(created.ArchivePath, exportPath);
        Assert.True(File.Exists(exportPath));

        var restore = await backupOp.RestoreBackupAsync(exportPath);
        Assert.True(restore.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(restore.PreRestoreBackupPath));
        Assert.True(File.Exists(restore.PreRestoreBackupPath));
    }

    private async Task<ServiceProvider> InitAsync()
    {
        var storage = WanxiangStorageOptions.Resolve(explicitDataDir: _tempRoot, environmentName: "Testing");
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();

        var auth = sp.GetRequiredService<AuthenticationService>();
        var user = await auth.LoginAsync("admin", "Admin@12345");
        var session = sp.GetRequiredService<CurrentUserSession>();
        session.SignIn(user);
        session.SignInAdmin(user);
        return sp;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
