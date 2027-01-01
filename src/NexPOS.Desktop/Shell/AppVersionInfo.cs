using System.Reflection;

namespace NexPOS.Desktop.Shell;

/// <summary>
/// 统一读取程序集构建版本号（自动对齐 CI/Release 注入的 Version / InformationalVersion）。
/// </summary>
public static class AppVersionInfo
{
    private static readonly (string Badge, string FullText) Current = ReadCurrentAssemblyVersion();

    /// <summary>左上角胶囊徽章显示的简洁版本号（例如 v1.0.0 或 v1.0.1-dev）。</summary>
    public static string DisplayBadge => Current.Badge;

    /// <summary>鼠标悬停 ToolTip 显示的完整构建版本信息（例如 NexPOS v1.0.1+c63d21d）。</summary>
    public static string FullDisplayText => Current.FullText;

    private static (string Badge, string FullText) ReadCurrentAssemblyVersion()
    {
        var assembly = typeof(AppVersionInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return Format(informational, assembly.GetName().Version);
    }

    public static (string Badge, string FullText) Format(string? informationalVersion, Version? assemblyVersion)
    {
        var raw = informationalVersion?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            var fallback = assemblyVersion is not null
                ? $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(0, assemblyVersion.Build)}"
                : "1.0.0";
            return ($"v{fallback}", $"NexPOS v{fallback}");
        }

        var normalizedFull = raw.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? raw[1..] : raw;
        var plusIdx = normalizedFull.IndexOf('+');
        var coreWithPre = plusIdx >= 0 ? normalizedFull[..plusIdx] : normalizedFull;

        var dashIdx = coreWithPre.IndexOf('-');
        string badgeCore;
        if (dashIdx >= 0)
        {
            var baseSemver = coreWithPre[..dashIdx];
            var prePart = coreWithPre[(dashIdx + 1)..];
            var preLabel = prePart.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            badgeCore = string.IsNullOrWhiteSpace(preLabel) ? baseSemver : $"{baseSemver}-{preLabel}";
        }
        else
        {
            badgeCore = coreWithPre;
        }

        return ($"v{badgeCore}", $"NexPOS v{normalizedFull}");
    }
}
