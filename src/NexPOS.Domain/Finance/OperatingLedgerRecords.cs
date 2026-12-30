using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Finance;

/// <summary>
/// 轻量化经营收支分类（FM-06：内置 3 项经营收入 + 9 项经营费用，支持自定义扩展与月度固定费用标记）。
/// </summary>
public sealed class OperatingCategory
{
    public const string DirectionIncome = "INCOME";
    public const string DirectionExpense = "EXPENSE";

    public long Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Direction { get; private set; } = DirectionExpense;
    public bool IsSystem { get; private set; }
    public bool IsFixedMonthly { get; private set; }
    public int Sort { get; private set; }
    public bool Enabled { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private OperatingCategory() { }

    public static OperatingCategory Create(
        string name,
        string direction,
        bool isSystem,
        bool isFixedMonthly,
        int sort,
        DateTime utcNow)
    {
        var cleanName = NormalizeName(name);
        var dir = NormalizeDirection(direction);
        return new OperatingCategory
        {
            Name = cleanName,
            Direction = dir,
            IsSystem = isSystem,
            IsFixedMonthly = isFixedMonthly,
            Sort = sort,
            Enabled = true,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(string name, bool isFixedMonthly, int sort, bool enabled, DateTime utcNow)
    {
        Name = NormalizeName(name);
        IsFixedMonthly = isFixedMonthly;
        Sort = sort;
        Enabled = enabled;
        UpdatedAtUtc = utcNow;
    }

    public static string NormalizeDirection(string? direction)
    {
        var dir = (direction ?? string.Empty).Trim().ToUpperInvariant();
        if (dir is not (DirectionIncome or DirectionExpense))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "收支类型必须为 INCOME（经营收入）或 EXPENSE（经营费用）。");
        }
        return dir;
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 64)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "收支分类名称不能为空且不得超过 64 个字符。");
        }
        return trimmed;
    }
}

/// <summary>
/// 轻量化经营收支流水（FM-06：登记房租、水电、人工、物流、手续费、补贴等非销售类经营收支）。
/// 商品采购、会员充值、店主注资等资金往来不得计入本表。
/// </summary>
public sealed class OperatingEntry
{
    public long Id { get; private set; }
    public DateTime BusinessDate { get; private set; }
    public string Direction { get; private set; } = OperatingCategory.DirectionExpense;
    public long CategoryId { get; private set; }
    public string CategoryName { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public string PayMethod { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;
    public string? Remark { get; private set; }
    public string OperatorName { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private OperatingEntry() { }

    public static OperatingEntry Create(
        DateTime businessDate,
        string direction,
        long categoryId,
        string categoryName,
        decimal amount,
        string? payMethod,
        string summary,
        string? remark,
        string operatorName,
        DateTime utcNow)
    {
        var dir = OperatingCategory.NormalizeDirection(direction);
        var roundedAmount = PosMath.RoundHalfUp(amount);
        if (roundedAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "收支金额必须大于 0。");
        }

        var cleanSummary = (summary ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanSummary) || cleanSummary.Length > 120)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "摘要不能为空且不得超过 120 个字符。");
        }

        var cleanCatName = (categoryName ?? string.Empty).Trim();
        if (categoryId <= 0 || string.IsNullOrWhiteSpace(cleanCatName))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "必须选择有效的收支分类。");
        }

        return new OperatingEntry
        {
            BusinessDate = businessDate.Date,
            Direction = dir,
            CategoryId = categoryId,
            CategoryName = cleanCatName,
            Amount = roundedAmount,
            PayMethod = string.IsNullOrWhiteSpace(payMethod) ? "其他" : payMethod.Trim(),
            Summary = cleanSummary,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            OperatorName = string.IsNullOrWhiteSpace(operatorName) ? "System" : operatorName.Trim(),
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(
        DateTime businessDate,
        string direction,
        long categoryId,
        string categoryName,
        decimal amount,
        string? payMethod,
        string summary,
        string? remark,
        DateTime utcNow)
    {
        var dir = OperatingCategory.NormalizeDirection(direction);
        var roundedAmount = PosMath.RoundHalfUp(amount);
        if (roundedAmount <= 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "收支金额必须大于 0。");
        }

        var cleanSummary = (summary ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanSummary) || cleanSummary.Length > 120)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "摘要不能为空且不得超过 120 个字符。");
        }

        var cleanCatName = (categoryName ?? string.Empty).Trim();
        if (categoryId <= 0 || string.IsNullOrWhiteSpace(cleanCatName))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "必须选择有效的收支分类。");
        }

        BusinessDate = businessDate.Date;
        Direction = dir;
        CategoryId = categoryId;
        CategoryName = cleanCatName;
        Amount = roundedAmount;
        PayMethod = string.IsNullOrWhiteSpace(payMethod) ? "其他" : payMethod.Trim();
        Summary = cleanSummary;
        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        UpdatedAtUtc = utcNow;
    }
}
