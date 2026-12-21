using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Goods;

/// <summary>
/// 商品分类（对应旧版 gms_goods_category，单店去租户）。ParentId 为 0 表示一级分类。
/// </summary>
public sealed class ProductCategory
{
    public const long RootParentId = 0;

    public long Id { get; private set; }
    public long ParentId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Icon { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private ProductCategory()
    {
    }

    public static ProductCategory Create(long parentId, string name, string? icon, DateTime utcNow)
    {
        var category = new ProductCategory { CreatedAtUtc = utcNow };
        category.SetParent(parentId);
        category.Update(name, icon, utcNow);
        return category;
    }

    /// <summary>为 P6 历史数据导入保留原始主键与父子关系。</summary>
    public static ProductCategory Restore(long id, long parentId, string name, string? icon, DateTime createdAtUtc, DateTime updatedAtUtc)
    {
        var category = new ProductCategory
        {
            Id = id,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = updatedAtUtc
        };
        category.SetParent(parentId);
        category.Update(name, icon, updatedAtUtc);
        category.Id = id;
        return category;
    }

    public void SetParent(long parentId)
    {
        if (parentId < 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "父分类不合法。");
        }

        ParentId = parentId;
    }

    public void Update(string name, string? icon, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 16)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "分类名称不能为空且不得超过 16 个字符。");
        }

        Name = name.Trim();
        Icon = string.IsNullOrWhiteSpace(icon) ? null : icon.Trim().Length <= 255
            ? icon.Trim()
            : throw new BusinessException(BizErrorCode.ValidationFailed, "分类图标路径不得超过 255 个字符。");
        UpdatedAtUtc = utcNow;
    }
}
