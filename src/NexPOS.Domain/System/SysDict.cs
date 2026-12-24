using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>系统字典主表（1:1 对齐旧版 sys_dict）。</summary>
public sealed class SysDict
{
    public long Id { get; private set; }
    public string DictName { get; private set; } = string.Empty;
    public string? DictDesc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private SysDict() { }

    public static SysDict Create(string dictName, string? dictDesc, DateTime utcNow)
    {
        var name = ValidateName(dictName);
        return new SysDict
        {
            DictName = name,
            DictDesc = NormalizeOptional(dictDesc, 250),
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(string dictName, string? dictDesc, DateTime utcNow)
    {
        DictName = ValidateName(dictName);
        DictDesc = NormalizeOptional(dictDesc, 250);
        UpdatedAtUtc = utcNow;
    }

    private static string ValidateName(string dictName)
    {
        var v = (dictName ?? string.Empty).Trim();
        if (v.Length is < 1 or > 64)
            throw new BusinessException(BizErrorCode.ValidationFailed, "字典名称长度必须在 1 到 64 个字符之间。");
        return v;
    }

    private static string? NormalizeOptional(string? text, int maxLen)
    {
        var v = text?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length > maxLen ? v[..maxLen] : v;
    }
}
