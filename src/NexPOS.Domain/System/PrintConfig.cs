using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>单店小票打印配置（对应旧版 sys_print_config 的单店部分）。主键固定为 1。</summary>
public sealed class PrintConfig
{
    public const long SingletonId = 1;

    public long Id { get; private set; }
    public string Header { get; private set; } = "绿叶超市蒙山店";
    public string? Phone { get; private set; }
    public string? Address { get; private set; }
    public string? WelcomeText { get; private set; }
    public string? FooterText { get; private set; }
    public bool AutoPrint { get; private set; }
    public bool OpenCashDrawer { get; private set; }
    public int FeedLines { get; private set; } = 4;
    public DateTime UpdatedAtUtc { get; private set; }

    private PrintConfig()
    {
    }

    public static PrintConfig CreateDefault(DateTime utcNow)
    {
        return new PrintConfig
        {
            Id = SingletonId,
            Header = "绿叶超市蒙山店",
            FooterText = "谢谢惠顾，欢迎再次光临！",
            AutoPrint = true,
            OpenCashDrawer = false,
            FeedLines = 4,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(
        string header,
        string? phone,
        string? address,
        string? welcomeText,
        string? footerText,
        bool autoPrint,
        bool openCashDrawer,
        DateTime utcNow,
        int feedLines = 4)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Trim().Length > 128)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "小票抬头不能为空且不得超过 128 个字符。");
        }

        if (feedLines is < 0 or > 10)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "切纸前走纸行数必须在 0 到 10 之间。");
        }

        Header = header.Trim();
        Phone = Limit(phone, 64);
        Address = Limit(address, 256);
        WelcomeText = Limit(welcomeText, 256);
        FooterText = Limit(footerText, 256);
        AutoPrint = autoPrint;
        OpenCashDrawer = openCashDrawer;
        FeedLines = feedLines;
        UpdatedAtUtc = utcNow;
    }

    private static string? Limit(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new BusinessException(BizErrorCode.ValidationFailed, $"输入内容不得超过 {maxLength} 个字符。");
    }
}
