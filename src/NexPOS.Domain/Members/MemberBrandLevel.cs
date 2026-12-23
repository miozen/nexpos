using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Members;

/// <summary>
/// 会员 × 品牌等级（旧版 ums_member_brand_level）。brand 保存品牌 ID 字符串，一个会员一个品牌仅一行。
/// 旧版保存时不校验等级是否在字典或品牌开放等级内，这里保持该行为。
/// </summary>
public sealed class MemberBrandLevel
{
    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Brand { get; private set; } = string.Empty;
    public string LevelCode { get; private set; } = string.Empty;
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private MemberBrandLevel()
    {
    }

    public static MemberBrandLevel Create(long memberId, string brand, string levelCode, DateTime utcNow)
    {
        if (memberId <= 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "会员ID无效。");
        }

        if (string.IsNullOrWhiteSpace(brand) || brand.Trim().Length > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "品牌不能为空且不得超过 50 个字符。");
        }

        if (string.IsNullOrWhiteSpace(levelCode) || levelCode.Trim().Length > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "等级编码不能为空且不得超过 50 个字符。");
        }

        return new MemberBrandLevel
        {
            MemberId = memberId,
            Brand = brand.Trim(),
            LevelCode = levelCode.Trim(),
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    public static MemberBrandLevel Restore(long id, long memberId, string brand, string levelCode, DateTime createTime, DateTime updateTime)
    {
        var level = Create(memberId, brand, levelCode, createTime);
        level.Id = id;
        level.CreateTime = createTime;
        level.UpdateTime = updateTime;
        return level;
    }

    public void UpdateLevel(string levelCode, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(levelCode) || levelCode.Trim().Length > 50)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "等级编码不能为空且不得超过 50 个字符。");
        }

        LevelCode = levelCode.Trim();
        UpdateTime = utcNow;
    }
}
