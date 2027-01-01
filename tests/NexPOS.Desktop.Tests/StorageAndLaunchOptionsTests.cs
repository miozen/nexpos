using System.IO;
using NexPOS.Application.Abstractions;
using NexPOS.Desktop.Shell;
using Xunit;

namespace NexPOS.Desktop.Tests;

public sealed class StorageAndLaunchOptionsTests
{
    [Fact]
    public void Resolve_UsesDevRootStructure_OnlyInDevelopment()
    {
        var devRoot = Path.Combine(Path.GetTempPath(), "WanxiangDataRootSample");
        var localApp = Path.Combine(Path.GetTempPath(), "WanxiangLocalAppSample");

        var devOptions = WanxiangStorageOptions.Resolve(
            explicitDataDir: null,
            wanxiangDataRootEnv: devRoot,
            environmentName: "Development",
            localAppDataPath: localApp);

        Assert.Equal(Path.Combine(devRoot, "dev"), devOptions.DataDirectory);
        Assert.Equal(Path.Combine(devRoot, "dev", "nexpos.db"), devOptions.DatabasePath);
        Assert.Equal(Path.Combine(devRoot, "backup"), devOptions.BackupDirectory);
        Assert.Equal(Path.Combine(devRoot, "logs"), devOptions.LogsDirectory);

        var prodOptions = WanxiangStorageOptions.Resolve(
            explicitDataDir: null,
            wanxiangDataRootEnv: devRoot,
            environmentName: "Production",
            localAppDataPath: localApp);

        Assert.Equal(Path.Combine(localApp, "NexPOS", "data"), prodOptions.DataDirectory);
        Assert.Equal(Path.Combine(localApp, "NexPOS", "logs"), prodOptions.LogsDirectory);
    }

    [Fact]
    public void BuildLaunchOptions_RespectsCliDataDirPrecedenceOverEnvironment()
    {
        var cliDir = Path.Combine(Path.GetTempPath(), "wx_cli_override");
        var envDir = Path.Combine(Path.GetTempPath(), "wx_env_override");

        var launch = DesktopCompositionRoot.BuildLaunchOptions(
            args: ["--data-dir", cliDir, "--smoke-exit", "smoke.json", "--smoke-hold-ms", "1500"],
            baseDirectory: AppContext.BaseDirectory,
            getEnvironmentVariable: key => key switch
            {
                "WANXIANG_DATA_DIR" => envDir,
                "WANXIANG_ENVIRONMENT" => "Development",
                _ => null
            });

        Assert.Equal(Path.GetFullPath(cliDir), launch.Storage.DataDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(cliDir), "nexpos.db"), launch.Storage.DatabasePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(cliDir), "logs"), launch.Storage.LogsDirectory);
        Assert.Equal("smoke.json", launch.SmokeReportPath);
        Assert.Equal(1500, launch.SmokeHoldMs);
    }

    [Fact]
    public void Resolve_UsesParentUnifiedRoot_WhenRunningFromInstalledAppSubdirectory()
    {
        var unifiedRoot = Path.Combine(Path.GetTempPath(), "NexPOS_UnifiedRootSample");
        var appDir = Path.Combine(unifiedRoot, "app");

        var options = WanxiangStorageOptions.Resolve(
            explicitDataDir: null,
            wanxiangDataRootEnv: null,
            environmentName: "Production",
            localAppDataPath: Path.Combine(Path.GetTempPath(), "ShouldNotUseLocalApp"),
            appBaseDirectory: appDir);

        Assert.Equal(Path.Combine(unifiedRoot, "data"), options.DataDirectory);
        Assert.Equal(Path.Combine(unifiedRoot, "data", "nexpos.db"), options.DatabasePath);
        Assert.Equal(Path.Combine(unifiedRoot, "data", "assets"), options.AssetsDirectory);
        Assert.Equal(Path.Combine(unifiedRoot, "backup"), options.BackupDirectory);
        Assert.Equal(Path.Combine(unifiedRoot, "backup", "pre-restore"), options.PreRestoreDirectory);
        Assert.Equal(Path.Combine(unifiedRoot, "logs"), options.LogsDirectory);
    }

    [Fact]
    public void BuildLaunchOptions_AutoResolvesUnifiedRootFromAppSubdir_AndAllowsExplicitOverride()
    {
        var unifiedRoot = Path.Combine(Path.GetTempPath(), $"NexPOS_LaunchRoot_{Guid.NewGuid():N}");
        var appDir = Path.Combine(unifiedRoot, "app");
        Directory.CreateDirectory(appDir);
        try
        {
            var launchDefault = DesktopCompositionRoot.BuildLaunchOptions(
                args: [],
                baseDirectory: appDir,
                getEnvironmentVariable: _ => null);

            Assert.Equal(Path.Combine(unifiedRoot, "data"), launchDefault.Storage.DataDirectory);
            Assert.Equal(Path.Combine(unifiedRoot, "data", "nexpos.db"), launchDefault.Storage.DatabasePath);
            Assert.Equal(Path.Combine(unifiedRoot, "backup"), launchDefault.Storage.BackupDirectory);
            Assert.Equal(Path.Combine(unifiedRoot, "logs"), launchDefault.Storage.LogsDirectory);

            var overrideDir = Path.Combine(Path.GetTempPath(), "NexPOS_ExplicitOverride");
            var launchOverride = DesktopCompositionRoot.BuildLaunchOptions(
                args: ["--data-dir", overrideDir],
                baseDirectory: appDir,
                getEnvironmentVariable: _ => null);

            Assert.Equal(Path.GetFullPath(overrideDir), launchOverride.Storage.DataDirectory);
        }
        finally
        {
            if (Directory.Exists(unifiedRoot))
            {
                Directory.Delete(unifiedRoot, recursive: true);
            }
        }
    }
}
