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
        Assert.Equal(Path.Combine(devRoot, "dev", "wanxiang.db"), devOptions.DatabasePath);
        Assert.Equal(Path.Combine(devRoot, "backup"), devOptions.BackupDirectory);
        Assert.Equal(Path.Combine(devRoot, "logs"), devOptions.LogsDirectory);

        var prodOptions = WanxiangStorageOptions.Resolve(
            explicitDataDir: null,
            wanxiangDataRootEnv: devRoot,
            environmentName: "Production",
            localAppDataPath: localApp);

        Assert.Equal(Path.Combine(localApp, "WanxiangPOS", "data"), prodOptions.DataDirectory);
        Assert.Equal(Path.Combine(localApp, "WanxiangPOS", "logs"), prodOptions.LogsDirectory);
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
        Assert.Equal(Path.Combine(Path.GetFullPath(cliDir), "wanxiang.db"), launch.Storage.DatabasePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(cliDir), "logs"), launch.Storage.LogsDirectory);
        Assert.Equal("smoke.json", launch.SmokeReportPath);
        Assert.Equal(1500, launch.SmokeHoldMs);
    }
}
