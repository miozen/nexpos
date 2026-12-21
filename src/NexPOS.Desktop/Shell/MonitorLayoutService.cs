using System.Runtime.InteropServices;

namespace NexPOS.Desktop.Shell;

public sealed record MonitorBounds(
    string DeviceName,
    bool IsPrimary,
    int LeftPx,
    int TopPx,
    int WidthPx,
    int HeightPx);

/// <summary>
/// 基于 Win32 EnumDisplayMonitors 探测物理显示器拓扑，避免引入 WinForms 依赖。
/// </summary>
public static class MonitorLayoutService
{
    private const uint MonitorInfoPrimaryFlag = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    public static IReadOnlyList<MonitorBounds> GetMonitors()
    {
        var list = new List<MonitorBounds>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref info))
            {
                list.Add(new MonitorBounds(
                    info.szDevice,
                    (info.dwFlags & MonitorInfoPrimaryFlag) != 0,
                    info.rcMonitor.Left,
                    info.rcMonitor.Top,
                    info.rcMonitor.Right - info.rcMonitor.Left,
                    info.rcMonitor.Bottom - info.rcMonitor.Top));
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static MonitorBounds? SelectSecondaryMonitor(IReadOnlyList<MonitorBounds> monitors)
        => monitors.FirstOrDefault(m => !m.IsPrimary);

    public static string BuildTopologySummary(IReadOnlyList<MonitorBounds> monitors)
    {
        var secondary = SelectSecondaryMonitor(monitors);
        return secondary is not null
            ? $"检测到 {monitors.Count} 块屏幕；副屏已定位至 {secondary.DeviceName} ({secondary.WidthPx}x{secondary.HeightPx})"
            : $"检测到 {monitors.Count} 块屏幕；未接入独立副屏，已启用单屏安全降级";
    }
}
