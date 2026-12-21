using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>单店经营策略配置（对应旧版 sys_strategy 的单店部分）。主键固定为 1。</summary>
public sealed class BusinessStrategy
{
    public const long SingletonId = 1;

    public long Id { get; private set; }
    public bool LowStockAlertEnabled { get; private set; }
    public string DailyBackupTime { get; private set; } = "21:00";
    public int SnapshotRefreshMinutes { get; private set; }
    public bool CloudSyncEnabled { get; private set; }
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
            UpdatedAtUtc = utcNow
        };
    }

    public void Update(
        bool lowStockAlertEnabled,
        string dailyBackupTime,
        int snapshotRefreshMinutes,
        bool cloudSyncEnabled,
        DateTime utcNow)
    {
        if (!TimeSpan.TryParseExact(dailyBackupTime, @"hh\:mm", null, out var parsed) || parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "每日备份时间必须为 HH:mm 格式。");
        }

        if (snapshotRefreshMinutes < 1 || snapshotRefreshMinutes > 720)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "快照刷新间隔必须在 1 到 720 分钟之间。");
        }

        LowStockAlertEnabled = lowStockAlertEnabled;
        DailyBackupTime = parsed.ToString(@"hh\:mm");
        SnapshotRefreshMinutes = snapshotRefreshMinutes;
        CloudSyncEnabled = cloudSyncEnabled;
        UpdatedAtUtc = utcNow;
    }
}
