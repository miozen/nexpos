using System.Globalization;
using System.Text;

namespace NexPOS.Domain.Shared;

/// <summary>
/// 零第三方依赖中文拼音首字母提取器（DEF-006）：
/// 利用 zh-CN 拼音排序规则将汉字映射为大写拼音首字母，保留 ASCII 字母与数字，用于生成商品助记码。
/// </summary>
public static class ChinesePinyinHelper
{
    private static readonly CompareInfo ZhCompare = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    // 按 zh-CN 拼音排序的各声母起始边界字符（不含 I/U/V）
    private static readonly (string Boundary, char Initial)[] Boundaries =
    [
        ("匝", 'Z'), ("压", 'Y'), ("昔", 'X'), ("挖", 'W'), ("塌", 'T'),
        ("撒", 'S'), ("然", 'R'), ("期", 'Q'), ("啪", 'P'), ("哦", 'O'),
        ("拿", 'N'), ("妈", 'M'), ("垃", 'L'), ("喀", 'K'), ("击", 'J'),
        ("哈", 'H'), ("噶", 'G'), ("发", 'F'), ("蛾", 'E'), ("搭", 'D'),
        ("擦", 'C'), ("芭", 'B'), ("啊", 'A')
    ];

    public static string? GetInitials(string? text, int maxLength = 50)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var ch in text.Trim())
        {
            if (sb.Length >= maxLength)
            {
                break;
            }

            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
            else if (ch >= 0x4E00 && ch <= 0x9FA5)
            {
                var initial = ResolveHanziInitial(ch);
                if (initial != '\0')
                {
                    sb.Append(initial);
                }
            }
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static char ResolveHanziInitial(char ch)
    {
        var s = ch.ToString();
        if (ZhCompare.Compare(s, "啊", CompareOptions.None) < 0)
        {
            return 'A';
        }

        foreach (var (boundary, initial) in Boundaries)
        {
            if (ZhCompare.Compare(s, boundary, CompareOptions.None) >= 0)
            {
                return initial;
            }
        }

        return 'A';
    }
}
