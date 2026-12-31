using NexPOS.Domain.Shared;

namespace NexPOS.Domain.Inventory;

/// <summary>
/// 周转预警每日快照（对应旧版 gms_turnover_warning_snapshot）。
/// 旧版后端在查询今日预警时静默落库，用于近 30 天趋势与高频黑榜。
/// </summary>
public sealed class TurnoverWarningSnapshot
{
    public long Id { get; private set; }
    public DateTime SnapshotDate { get; private set; }
    public int ReplenishCount { get; private set; }
    public int DeadStockCount { get; private set; }
    public string TopReplenishGoods { get; private set; } = string.Empty;
    public string TopDeadStockGoods { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    private TurnoverWarningSnapshot()
    {
    }

    public static TurnoverWarningSnapshot Create(
        DateTime snapshotDate,
        int replenishCount,
        int deadStockCount,
        string? topReplenishGoods,
        string? topDeadStockGoods,
        DateTime utcNow)
    {
        if (replenishCount < 0 || deadStockCount < 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "周转预警快照计数不能为负数。");
        }

        return new TurnoverWarningSnapshot
        {
            SnapshotDate = snapshotDate.Date,
            ReplenishCount = replenishCount,
            DeadStockCount = deadStockCount,
            TopReplenishGoods = Cut(topReplenishGoods, 512) ?? string.Empty,
            TopDeadStockGoods = Cut(topDeadStockGoods, 512) ?? string.Empty,
            CreatedAtUtc = utcNow
        };
    }

    public void Update(int replenishCount, int deadStockCount, string? topReplenishGoods, string? topDeadStockGoods, DateTime utcNow)
    {
        if (replenishCount < 0 || deadStockCount < 0)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "周转预警快照计数不能为负数。");
        }

        ReplenishCount = replenishCount;
        DeadStockCount = deadStockCount;
        TopReplenishGoods = Cut(topReplenishGoods, 512) ?? string.Empty;
        TopDeadStockGoods = Cut(topDeadStockGoods, 512) ?? string.Empty;
        CreatedAtUtc = utcNow;
    }

    private static string? Cut(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}
