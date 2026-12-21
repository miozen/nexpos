namespace NexPOS.Desktop.Members;

/// <summary>
/// 旧版 MemberSmartSearch.querySearch 的输入拦截规则：
/// 纯数字（手机号/条码）少于 4 位不发请求；含汉字或字母时 1 位即可搜索。
/// </summary>
public static class MemberQuickSearchPolicy
{
    public static bool IsPureDigits(string value) =>
        value.Length > 0 && value.All(c => c >= '0' && c <= '9');

    public static bool ShouldSearch(string? value)
    {
        var term = (value ?? string.Empty).Trim();
        if (term.Length == 0)
        {
            return false;
        }

        return !IsPureDigits(term) || term.Length >= 4;
    }

    // 旧版 el-select 上下键在候选间移动，到头/尾停止，不循环。
    public static int MoveIndex(int current, int delta, int count)
    {
        if (count <= 0)
        {
            return -1;
        }

        if (current < 0)
        {
            return delta > 0 ? 0 : count - 1;
        }

        return Math.Clamp(current + delta, 0, count - 1);
    }
}
