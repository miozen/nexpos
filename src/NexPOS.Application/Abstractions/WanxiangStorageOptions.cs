namespace NexPOS.Application.Abstractions;

/// <summary>
/// 运行环境路径解析结果：明确隔离开发、测试、生产数据、日志与备份目录，绝不落入源码仓。
/// </summary>
public sealed class WanxiangStorageOptions
{
    public string EnvironmentName { get; init; } = "Production";
    public string DataDirectory { get; init; } = string.Empty;
    public string DatabasePath { get; init; } = string.Empty;
    public string AssetsDirectory { get; init; } = string.Empty;
    public string BackupDirectory { get; init; } = string.Empty;
    public string PreRestoreDirectory { get; init; } = string.Empty;
    public string LogsDirectory { get; init; } = string.Empty;
    public string StagingDirectory { get; init; } = string.Empty;
    public string RestoreStateMarkerPath { get; init; } = string.Empty;

    public static WanxiangStorageOptions Resolve(
        string? explicitDataDir = null,
        string? wanxiangDataRootEnv = null,
        string? environmentName = null,
        string? localAppDataPath = null,
        string? appBaseDirectory = null)
    {
        var effectiveEnv = string.IsNullOrWhiteSpace(environmentName) ? "Production" : environmentName.Trim();

        if (!string.IsNullOrWhiteSpace(explicitDataDir))
        {
            var root = Path.GetFullPath(explicitDataDir.Trim());
            var backupDir = Path.Combine(root, "backup");
            var stagingDir = Path.Combine(root, "staging");
            return new WanxiangStorageOptions
            {
                EnvironmentName = effectiveEnv,
                DataDirectory = root,
                DatabasePath = Path.Combine(root, "nexpos.db"),
                AssetsDirectory = Path.Combine(root, "assets"),
                BackupDirectory = backupDir,
                PreRestoreDirectory = Path.Combine(backupDir, "pre-restore"),
                LogsDirectory = Path.Combine(root, "logs"),
                StagingDirectory = stagingDir,
                RestoreStateMarkerPath = Path.Combine(stagingDir, "restore-state.json")
            };
        }

        if (effectiveEnv.Equals("Development", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(wanxiangDataRootEnv))
        {
            var envRoot = Path.GetFullPath(wanxiangDataRootEnv.Trim());
            var devDataDir = Path.Combine(envRoot, "dev");
            var backupDir = Path.Combine(envRoot, "backup");
            var stagingDir = Path.Combine(devDataDir, "staging");
            return new WanxiangStorageOptions
            {
                EnvironmentName = effectiveEnv,
                DataDirectory = devDataDir,
                DatabasePath = Path.Combine(devDataDir, "nexpos.db"),
                AssetsDirectory = Path.Combine(devDataDir, "assets"),
                BackupDirectory = backupDir,
                PreRestoreDirectory = Path.Combine(backupDir, "pre-restore"),
                LogsDirectory = Path.Combine(envRoot, "logs"),
                StagingDirectory = stagingDir,
                RestoreStateMarkerPath = Path.Combine(stagingDir, "restore-state.json")
            };
        }

        if (TryResolveUnifiedInstallRoot(appBaseDirectory, out var unifiedRoot))
        {
            return BuildRootLayout(effectiveEnv, unifiedRoot);
        }

        var appLocal = !string.IsNullOrWhiteSpace(localAppDataPath)
            ? localAppDataPath
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var prodRoot = Path.GetFullPath(Path.Combine(appLocal, "NexPOS"));
        return BuildRootLayout(effectiveEnv, prodRoot);
    }

    private static bool TryResolveUnifiedInstallRoot(string? appBaseDirectory, out string unifiedRoot)
    {
        unifiedRoot = string.Empty;
        if (string.IsNullOrWhiteSpace(appBaseDirectory))
        {
            return false;
        }

        var trimmed = appBaseDirectory.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var fullAppDir = Path.GetFullPath(trimmed);
        var leafName = Path.GetFileName(fullAppDir);
        if (!string.Equals(leafName, "app", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parent = Directory.GetParent(fullAppDir);
        if (parent is null)
        {
            return false;
        }

        unifiedRoot = parent.FullName;
        return true;
    }

    private static WanxiangStorageOptions BuildRootLayout(string effectiveEnv, string rootPath)
    {
        var prodRoot = Path.GetFullPath(rootPath);
        var prodData = Path.Combine(prodRoot, "data");
        var prodBackup = Path.Combine(prodRoot, "backup");
        var prodStaging = Path.Combine(prodData, "staging");

        return new WanxiangStorageOptions
        {
            EnvironmentName = effectiveEnv,
            DataDirectory = prodData,
            DatabasePath = Path.Combine(prodData, "nexpos.db"),
            AssetsDirectory = Path.Combine(prodData, "assets"),
            BackupDirectory = prodBackup,
            PreRestoreDirectory = Path.Combine(prodBackup, "pre-restore"),
            LogsDirectory = Path.Combine(prodRoot, "logs"),
            StagingDirectory = prodStaging,
            RestoreStateMarkerPath = Path.Combine(prodStaging, "restore-state.json")
        };
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(AssetsDirectory);
        Directory.CreateDirectory(BackupDirectory);
        Directory.CreateDirectory(PreRestoreDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(StagingDirectory);
    }
}
