using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 会员等级字典（对应旧版 sys_dict_detail 的 memberType）。
/// 品牌通过 LevelCodes 开放其中若干等级用于商品定价矩阵；等级码保留旧版语义（如 LY_HG / WY_TS / AM_VIP）。
/// </summary>
public sealed class MemberLevel
{
    public long Id { get; private set; }
    public string LevelCode { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public int SortOrder { get; private set; }
    public bool Enabled { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private MemberLevel()
    {
    }

    public static MemberLevel Create(string levelCode, string displayName, int sortOrder, bool enabled, DateTime utcNow)
    {
        var level = new MemberLevel();
        level.Update(levelCode, displayName, sortOrder, enabled, utcNow);
        return level;
    }

    /// <summary>为 P6 历史数据导入保留原始主键。</summary>
    public static MemberLevel Restore(long id, string levelCode, string displayName, int sortOrder, bool enabled, DateTime utcNow)
    {
        var level = Create(levelCode, displayName, sortOrder, enabled, utcNow);
        level.Id = id;
        return level;
    }

    public void Update(string levelCode, string displayName, int sortOrder, bool enabled, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(levelCode) || levelCode.Trim().Length > 32)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "等级编码不能为空且不得超过 32 个字符。");
        }

        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "等级名称不能为空且不得超过 64 个字符。");
        }

        LevelCode = levelCode.Trim().ToUpperInvariant();
        DisplayName = displayName.Trim();
        SortOrder = sortOrder;
        Enabled = enabled;
        UpdatedAtUtc = utcNow;
    }

    public void SetEnabled(bool enabled, DateTime utcNow)
    {
        Enabled = enabled;
        UpdatedAtUtc = utcNow;
    }
}
