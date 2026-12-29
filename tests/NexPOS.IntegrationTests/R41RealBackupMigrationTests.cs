using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using NexPOS.Infrastructure.LegacyImport;
using Xunit;
using Xunit.Abstractions;

namespace NexPOS.IntegrationTests;

public sealed class R41RealBackupMigrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly ITestOutputHelper _output;

    public R41RealBackupMigrationTests(ITestOutputHelper output)
    {
        _output = output;
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r41_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void MariaDbDumpParser_ParsesMultiLineValues_Escapes_AndEmbeddedDelimiters()
    {
        var sql = """
            CREATE TABLE `ums_member` (
              `id` bigint(20) NOT NULL,
              `name` varchar(24),
              `remark` varchar(255),
              `balance` decimal(10,2)
            ) ENGINE=InnoDB;
            INSERT INTO `ums_member` VALUES
            (1001,'张''三','含,逗号(括号);分号\n换行\\斜杠',123.45),
            (1002,'李四',NULL,0.00);
            """;

        var parser = new MariaDbDumpParser();
        var rows = new List<(string Table, IReadOnlyList<string> Cols, IReadOnlyList<string?> Vals)>();
        using var sr = new StringReader(sql);
        parser.Parse(sr, (t, c, v) => rows.Add((t, c, v)));

        Assert.Equal(2, rows.Count);
        Assert.Equal("ums_member", rows[0].Table);
        Assert.Equal("1001", rows[0].Vals[0]);
        Assert.Equal("张'三", rows[0].Vals[1]);
        Assert.Equal("含,逗号(括号);分号\n换行\\斜杠", rows[0].Vals[2]);
        Assert.Equal("123.45", rows[0].Vals[3]);
        Assert.Null(rows[1].Vals[2]);
    }

    [Fact]
    public async Task LegacyMigration_RejectsMultiTenantMix_AndZipSlip()
    {
        await using var sp = await InitAsync();
        var svc = sp.GetRequiredService<ILegacyMigrationService>();

        // 1. Multi-tenant mix must be rejected
        var multiTenantZip = Path.Combine(_tempRoot, "multi_tenant.zip");
        CreateSyntheticZip(multiTenantZip, """
            CREATE TABLE `ums_member` (
              `id` bigint(20) NOT NULL,
              `code` varchar(24),
              `name` varchar(24),
              `phone` varchar(24),
              `balance` decimal(10,2),
              `coupon` decimal(15,2),
              `deleted` tinyint(1),
              `tenant_id` bigint(20)
            );
            INSERT INTO `ums_member` VALUES
            (1,'M1','甲','13800000001',10.00,0.00,0,0),
            (2,'M2','乙','13800000002',20.00,0.00,0,2);
            """, includeAsset: false);

        var exTenant = await Assert.ThrowsAsync<BusinessException>(() => svc.DryRunAndReconcileAsync(multiTenantZip));
        Assert.Equal(BizErrorCode.ValidationFailed, exTenant.ErrorCode);
        Assert.Contains("多", exTenant.Message);

        // 2. Zip Slip must be rejected
        var slipZip = Path.Combine(_tempRoot, "zip_slip.zip");
        using (var archive = ZipFile.Open(slipZip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../evil.txt");
            using var w = new StreamWriter(entry.Open());
            w.Write("bad");
        }

        var exSlip = await Assert.ThrowsAsync<BusinessException>(() => svc.DryRunAndReconcileAsync(slipZip));
        Assert.Equal(BizErrorCode.BackupVerificationFailed, exSlip.ErrorCode);
    }

    [Fact]
    public async Task LegacyMigration_SyntheticBackup_ZeroDiffReconciliation_AndCloudSyncDisabled()
    {
        await using var sp = await InitAsync();
        var svc = sp.GetRequiredService<ILegacyMigrationService>();

        var zipPath = Path.Combine(_tempRoot, "synthetic_v1014.zip");
        CreateSyntheticZip(zipPath, """
            CREATE TABLE `flyway_schema_history` (`installed_rank` int, `version` varchar(50), `success` tinyint(1));
            INSERT INTO `flyway_schema_history` VALUES (1,'1.0.29',1);
            CREATE TABLE `gms_brand` (`id` bigint(20), `name` varchar(32), `tenant_id` bigint(20));
            INSERT INTO `gms_brand` VALUES (10,'绿叶',0);
            CREATE TABLE `gms_goods` (`id` bigint(20), `brand_id` bigint(20), `barcode` varchar(64), `name` varchar(64), `purchase_price` decimal(10,2), `sale_price` decimal(10,2), `vip_price` decimal(10,2), `coupon` decimal(10,2), `stock` decimal(10,3), `status` varchar(16), `tenant_id` bigint(20));
            INSERT INTO `gms_goods` VALUES (100,10,'69001','洗发水',12.50,30.00,25.00,5.00,15.500,'SALE',0);
            CREATE TABLE `ums_member` (`id` bigint(20), `code` varchar(24), `name` varchar(24), `type` varchar(16), `phone` varchar(24), `balance` decimal(10,2), `coupon` decimal(15,2), `deleted` tinyint(1), `tenant_id` bigint(20));
            INSERT INTO `ums_member` VALUES (2001,'88001122','张三','VIP','13800138000',128.80,32.50,0,0);
            CREATE TABLE `cloud_member_sync_config` (`id` bigint(20), `enabled` tinyint(1), `endpoint` varchar(255), `store_id` varchar(64), `signing_secret_base64` varchar(255), `search_hmac_secret_base64` varchar(255), `initial_backfill_batch_size` int);
            INSERT INTO `cloud_member_sync_config` VALUES (1,1,'https://sync.example/internal/v1/member-snapshots:batch','store-01','c2VjcmV0','c2VhcmNo',500);
            """, includeAsset: true);

        var report = await svc.DryRunAndReconcileAsync(zipPath);
        Assert.True(report.Succeeded, report.SummaryText);
        Assert.False(report.SwitchedToLive);
        Assert.Equal("V1.0.29", report.SourceSchemaVersion);
        Assert.True(report.CloudSyncDisabledForSafety);
        Assert.Equal(1, report.AssetsSourceCount);
        Assert.Equal(1, report.AssetsTargetCount);
        Assert.All(report.Metrics, m => Assert.True(m.Matched, $"{m.MetricName}: diff={m.Diff}"));
        Assert.Contains(report.Warnings, w => w.Contains("enabled=false"));

        // Verify live MigrateAndSwitchAsync completes without deadlock and creates PreRestore snapshot
        var progressLines = new List<string>();
        var liveReport = await svc.MigrateAndSwitchAsync(zipPath, new Progress<string>(s => progressLines.Add(s)));
        Assert.True(liveReport.Succeeded);
        Assert.True(liveReport.SwitchedToLive);
        Assert.False(string.IsNullOrWhiteSpace(liveReport.PreRestoreZipPath));
        Assert.True(File.Exists(liveReport.PreRestoreZipPath));
    }

    [Fact]
    [Trait("Category", "RealBackup")]
    public async Task RealV1014Backup_DryRunAndReconcile_AchievesZeroErrorAcrossAllTablesAndMetrics()
    {
        var realZip = Environment.GetEnvironmentVariable("NEXPOS_REAL_BACKUP_ZIP");
        if (string.IsNullOrWhiteSpace(realZip))
        {
            realZip = @"D:\20_Projects\nexpos\MoneyPOS_备份_1796038956129.zip";
        }

        if (!File.Exists(realZip))
        {
            _output.WriteLine($"Skipping RealBackup test because archive does not exist: {realZip}");
            return;
        }

        await using var sp = await InitAsync();
        var svc = sp.GetRequiredService<ILegacyMigrationService>();

        var report = await svc.DryRunAndReconcileAsync(realZip);

        _output.WriteLine(report.SummaryText);
        _output.WriteLine("=== CORE METRICS ===");
        foreach (var m in report.Metrics)
        {
            _output.WriteLine($"  [{(m.Matched ? "OK" : "DIFF")}] {m.MetricName}: src={m.SourceValue} tgt={m.TargetValue} diff={m.Diff}");
        }

        _output.WriteLine("=== DIRECT TABLES (NON-EMPTY) ===");
        foreach (var t in report.Tables.Where(x => x.Category == "直接迁移" && (x.SourceRowCount > 0 || !x.RowCountMatched)))
        {
            _output.WriteLine($"  [{(t.RowCountMatched ? "OK" : "DIFF")}] {t.SourceTable} -> {t.TargetTable}: src={t.SourceRowCount} tgt={t.TargetRowCount}");
        }

        _output.WriteLine("=== EXCLUDED/TRANSFORMED TABLES ===");
        foreach (var t in report.Tables.Where(x => x.Category != "直接迁移" && x.SourceRowCount > 0))
        {
            _output.WriteLine($"  [INFO] {t.SourceTable}: src={t.SourceRowCount} ({t.Note})");
        }

        Assert.True(report.Succeeded, report.SummaryText);
        Assert.True(report.ManifestFound);
        Assert.Equal("1.0.14", report.SourceAppVersion);
        Assert.Equal("V1.0.29", report.SourceSchemaVersion);
        Assert.True(report.CloudSyncDisabledForSafety);
        Assert.Equal(5, report.AssetsSourceCount);
        Assert.Equal(5, report.AssetsTargetCount);
        Assert.Equal(report.AssetsSourceBytes, report.AssetsTargetBytes);
        Assert.All(report.Tables.Where(t => t.Category == "直接迁移"), t => Assert.True(t.RowCountMatched, $"{t.SourceTable}: src={t.SourceRowCount} != tgt={t.TargetRowCount}"));
        Assert.All(report.Metrics, m => Assert.True(m.Matched, $"{m.MetricName}: src={m.SourceValue} != tgt={m.TargetValue}"));
    }

    private static void CreateSyntheticZip(string zipPath, string sqlContent, bool includeAsset)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifest = archive.CreateEntry("temp_synth/backup-manifest.json");
        using (var w = new StreamWriter(manifest.Open(), Encoding.UTF8))
        {
            w.Write("""{"appName":"MoneyPOS","appVersion":"1.0.14","backupTime":"2026-11-30 19:42:32","dbName":"money_pos"}""");
        }

        var sql = archive.CreateEntry("temp_synth/money_pos.sql");
        using (var w = new StreamWriter(sql.Open(), Encoding.UTF8))
        {
            w.Write(sqlContent);
        }

        if (includeAsset)
        {
            var img = archive.CreateEntry("temp_synth/assets/2026-10-26/sample.jpg");
            using var s = img.Open();
            var bytes = Encoding.UTF8.GetBytes("FAKE-JPEG-BYTES");
            s.Write(bytes, 0, bytes.Length);
        }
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
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignore temp cleanup errors
        }
    }
}
