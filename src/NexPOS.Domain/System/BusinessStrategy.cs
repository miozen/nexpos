using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 单店经营策略配置（1:1 复刻旧版 sys_strategy 的 7 项决策算法参数 + 单店运行开关）。主键固定为 1。
/// </summary>
public sealed class BusinessStrategy
{
    public const long SingletonId = 1;

    public long Id { get; private set; }
    public bool LowStockAlertEnabled { get; private set; }
    public string DailyBackupTime { get; private set; } = "21:00";
    public int SnapshotRefreshMinutes { get; private set; }
    public bool CloudSyncEnabled { get; private set; }

    // 旧版 sys_strategy 7 项决策看板核心算法参数
    public decimal TrafficOrderThreshold { get; private set; } = 1.0m;
    public decimal TrafficValueThreshold { get; private set; } = 50.0m;
    public int TurnoverLeadTime { get; private set; } = 3;
    public int TurnoverTargetDays { get; private set; } = 14;
    public int DeadStockDays { get; private set; } = 60;
    public int WeeklyAnalysisDays { get; private set; } = 180;
    public int MonthlyAnalysisDays { get; private set; } = 365;

    public DateTime UpdatedAtUtc { get; private set; }

    private BusinessStrategy()
    {
    }

    public static BusinessStrategy CreateDefault(DateTime utcNow)
    {
        return new BusinessStrategy
        {
            Id = SingletonId,
            LowStockAlertEnabled = true,
            DailyBackupTime = "21:00",
            SnapshotRefreshMinutes = 5,
            CloudSyncEnabled = false,
            TrafficOrderThreshold = 1.0m,
            TrafficValueThreshold = 50.0m,
            TurnoverLeadTime = 3,
            TurnoverTargetDays = 14,
            DeadStockDays = 60,
            WeeklyAnalysisDays = 180,
            MonthlyAnalysisDays = 365,
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(
        bool lowStockAlertEnabled,
        string dailyBackupTime,
        int snapshotRefreshMinutes,
        bool cloudSyncEnabled,
        DateTime utcNow,
        decimal? trafficOrderThreshold = null,
        decimal? trafficValueThreshold = null,
        int? turnoverLeadTime = null,
        int? turnoverTargetDays = null,
        int? deadStockDays = null,
        int? weeklyAnalysisDays = null,
        int? monthlyAnalysisDays = null)
    {
        if (!TimeSpan.TryParseExact(dailyBackupTime, @"hh\:mm", null, out var parsed) || parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "每日备份时间必须为 HH:mm 格式。");
        }

        if (snapshotRefreshMinutes < 1 || snapshotRefreshMinutes > 720)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "快照刷新间隔必须在 1 到 720 分钟之间。");
        }

        var tOrder = trafficOrderThreshold ?? TrafficOrderThreshold;
        var tValue = trafficValueThreshold ?? TrafficValueThreshold;
        var lead = turnoverLeadTime ?? TurnoverLeadTime;
        var target = turnoverTargetDays ?? TurnoverTargetDays;
        var dead = deadStockDays ?? DeadStockDays;
        var wDays = weeklyAnalysisDays ?? WeeklyAnalysisDays;
        var mDays = monthlyAnalysisDays ?? MonthlyAnalysisDays;

        if (tOrder < 0m) throw new BusinessException(BizErrorCode.ValidationFailed, "客流闲时单量阈值不能为负数。");
        if (tValue < 0m) throw new BusinessException(BizErrorCode.ValidationFailed, "客流闲时产出阈值不能为负数。");
        if (lead is < 1 or > 30) throw new BusinessException(BizErrorCode.ValidationFailed, "进货提前期必须在 1 到 30 天之间。");
        if (target is < 1 or > 90) throw new BusinessException(BizErrorCode.ValidationFailed, "期望备货天数必须在 1 到 90 天之间。");
        if (dead is < 7 or > 365) throw new BusinessException(BizErrorCode.ValidationFailed, "滞销商品判定天数必须在 7 到 365 天之间。");
        if (wDays is < 28 or > 365) throw new BusinessException(BizErrorCode.ValidationFailed, "周潮汐采样天数必须在 28 到 365 天之间。");
        if (mDays is < 60 or > 730) throw new BusinessException(BizErrorCode.ValidationFailed, "月潮汐采样天数必须在 60 到 730 天之间。");

        LowStockAlertEnabled = lowStockAlertEnabled;
        DailyBackupTime = parsed.ToString(@"hh\:mm");
        SnapshotRefreshMinutes = snapshotRefreshMinutes;
        CloudSyncEnabled = cloudSyncEnabled;
        TrafficOrderThreshold = tOrder;
        TrafficValueThreshold = tValue;
        TurnoverLeadTime = lead;
        TurnoverTargetDays = target;
        DeadStockDays = dead;
        WeeklyAnalysisDays = wDays;
        MonthlyAnalysisDays = mDays;
        UpdatedAtUtc = utcNow;
    }
}
