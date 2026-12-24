using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>系统字典详情表（1:1 对齐旧版 sys_dict_detail）。</summary>
public sealed class SysDictDetail
{
    public long Id { get; private set; }
    public string Dict { get; private set; } = string.Empty;
    public string Value { get; private set; } = string.Empty;
    public string CnDesc { get; private set; } = string.Empty;
    public string? EnDesc { get; private set; }
    public int Sort { get; private set; } = 999;
    public bool Hidden { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private SysDictDetail() { }

    public static SysDictDetail Create(string dict, string value, string cnDesc, string? enDesc, int sort, bool hidden, DateTime utcNow)
    {
        var d = (dict ?? string.Empty).Trim();
        if (d.Length is < 1 or > 64)
            throw new BusinessException(BizErrorCode.ValidationFailed, "所属字典不能为空。");
        var v = ValidateRequired(value, "字典值", 64);
        var cn = ValidateRequired(cnDesc, "中文描述", 256);
        return new SysDictDetail
        {
            Dict = d,
            Value = v,
            CnDesc = cn,
            EnDesc = string.IsNullOrWhiteSpace(enDesc) ? null : enDesc.Trim(),
            Sort = Math.Clamp(sort, 0, 999),
            Hidden = hidden,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(string value, string cnDesc, string? enDesc, int sort, bool hidden, DateTime utcNow)
    {
        Value = ValidateRequired(value, "字典值", 64);
        CnDesc = ValidateRequired(cnDesc, "中文描述", 256);
        EnDesc = string.IsNullOrWhiteSpace(enDesc) ? null : enDesc.Trim();
        Sort = Math.Clamp(sort, 0, 999);
        Hidden = hidden;
        UpdatedAtUtc = utcNow;
    }

    public void UpdateDictName(string newDictName, DateTime utcNow)
    {
        Dict = newDictName.Trim();
        UpdatedAtUtc = utcNow;
    }

    private static string ValidateRequired(string text, string label, int maxLen)
    {
        var v = (text ?? string.Empty).Trim();
        if (v.Length == 0 || v.Length > maxLen)
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{label}长度必须在 1 到 {maxLen} 个字符之间。");
        return v;
    }
}
