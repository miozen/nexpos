using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WanxiangPOS.Desktop.Pos;

/// <summary>Windows 打印队列摘要。</summary>
public sealed record WindowsPrinterSummary(string Name, bool IsDefault);

/// <summary>
/// Windows 打印队列 RAW ESC/POS 发送：1:1 复刻旧版 PrintServiceLookup + BYTE_ARRAY.AUTOSENSE 路径，
/// 从 PoC3.WpfHardware 验证实现移植到生产 Desktop（D-010/D-027 #24）。
/// 真机外设验收延后（D-027 #9），无打印机时枚举返回空、发送抛异常由调用方捕获降级。
/// </summary>
public static class WindowsRawPrinterService
{
    private const int PrinterEnumLocal = 0x00000002;
    private const int PrinterEnumConnections = 0x00000004;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo4
    {
        public string pPrinterName;
        public string pServerName;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public string pDocName;
        public string? pOutputFile;
        public string pDataType;
    }

    [DllImport("winspool.Drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr pPrinterEnum,
        uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.Drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinter(StringBuilder? pszBuffer, ref int pcchBuffer);

    [DllImport("winspool.Drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartDocPrinter(IntPtr hPrinter, int level, ref DocInfo di);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.Drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, byte[] pBytes, int dwCount, out int dwWritten);

    public static string? GetDefaultPrinterName()
    {
        int size = 0;
        GetDefaultPrinter(null, ref size);
        if (size <= 0)
        {
            return null;
        }

        var sb = new StringBuilder(size);
        return GetDefaultPrinter(sb, ref size) ? sb.ToString() : null;
    }

    public static IReadOnlyList<WindowsPrinterSummary> ListWindowsPrinters()
    {
        string? defaultName = GetDefaultPrinterName();
        EnumPrinters(PrinterEnumLocal | PrinterEnumConnections, null, 4, IntPtr.Zero, 0, out uint needed, out _);
        if (needed == 0)
        {
            return [];
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrinters(PrinterEnumLocal | PrinterEnumConnections, null, 4, buffer, needed, out _, out uint count))
            {
                return [];
            }

            var list = new List<WindowsPrinterSummary>((int)count);
            var structSize = Marshal.SizeOf<PrinterInfo4>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PrinterInfo4>(IntPtr.Add(buffer, i * structSize));
                if (!string.IsNullOrWhiteSpace(info.pPrinterName))
                {
                    list.Add(new WindowsPrinterSummary(info.pPrinterName,
                        string.Equals(info.pPrinterName, defaultName, StringComparison.OrdinalIgnoreCase)));
                }
            }
            return list;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>向指定打印队列发送 RAW 字节，返回实际写入字节数。</summary>
    public static int SendRawBytes(string printerName, byte[] bytes, string documentName = "WanxiangPOS-Receipt")
    {
        if (string.IsNullOrWhiteSpace(printerName))
        {
            throw new ArgumentException("打印机名称不能为空。", nameof(printerName));
        }
        ArgumentNullException.ThrowIfNull(bytes);

        if (!OpenPrinter(printerName, out var hPrinter, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法打开打印机“{printerName}”。");
        }

        try
        {
            var di = new DocInfo { pDocName = documentName, pDataType = "RAW" };
            if (!StartDocPrinter(hPrinter, 1, ref di))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "StartDocPrinter 失败。");
            }
            try
            {
                if (!StartPagePrinter(hPrinter))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "StartPagePrinter 失败。");
                }
                try
                {
                    if (!WritePrinter(hPrinter, bytes, bytes.Length, out var written))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "WritePrinter 失败。");
                    }
                    return written;
                }
                finally
                {
                    EndPagePrinter(hPrinter);
                }
            }
            finally
            {
                EndDocPrinter(hPrinter);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }
}
