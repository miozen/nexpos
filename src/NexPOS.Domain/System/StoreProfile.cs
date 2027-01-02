using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 单店门店基础档案（去除多租户体系，仅保留单店与云端 storeId 分区标识）。
/// </summary>
public sealed class StoreProfile
{
    public const string DefaultStoreCode = "store-01";
    public const string DefaultStoreName = "绿叶超市蒙山店";

    public long Id { get; private set; }
    public string StoreCode { get; private set; } = DefaultStoreCode;
    public string StoreName { get; private set; } = DefaultStoreName;
    public decimal CashFloatAmount { get; private set; }
    public decimal DefaultLowStockThreshold { get; private set; }
    public string? LogoPath { get; private set; }
    public string? IconPath { get; private set; }
    public string? Remark { get; private set; }
    public string? ContactPhone { get; private set; }
    public string? Address { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private StoreProfile()
    {
    }

    public static StoreProfile CreateDefault(DateTime utcNow)
    {
        return new StoreProfile
        {
            StoreCode = DefaultStoreCode,
            StoreName = DefaultStoreName,
            CashFloatAmount = 0.00m,
            DefaultLowStockThreshold = 5.000m,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };
    }

    public void UpdateProfile(string storeName, decimal cashFloatAmount, decimal lowStockThreshold, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(storeName))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "门店名称不能为空。");
        }

        var normalizedCash = PosMath.RoundHalfUp(cashFloatAmount, PosMath.MoneyScale);
        if (normalizedCash < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "备用金金额不能为负数。");
        }

        var normalizedThreshold = PosMath.RoundHalfUp(lowStockThreshold, PosMath.QuantityScale);
        if (normalizedThreshold < 0m)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "默认库存预警阈值不能为负数。");
        }

        StoreName = storeName.Trim();
        CashFloatAmount = normalizedCash;
        DefaultLowStockThreshold = normalizedThreshold;
        UpdatedAtUtc = utcNow;
    }

    public void UpdateStoreInfo(
        string storeName,
        string? logoPath,
        string? iconPath,
        string? remark,
        string? contactPhone,
        string? address,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(storeName) || storeName.Trim().Length > 128)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "门店名称不能为空且不得超过 128 个字符。");
        }

        StoreName = storeName.Trim();
        LogoPath = NormalizeOptional(logoPath, 256);
        IconPath = NormalizeOptional(iconPath, 256);
        Remark = NormalizeOptional(remark, 512);
        ContactPhone = NormalizeOptional(contactPhone, 64);
        Address = NormalizeOptional(address, 256);
        UpdatedAtUtc = utcNow;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength
            ? trimmed
            : throw new BusinessException(BizErrorCode.ValidationFailed, $"输入内容不得超过 {maxLength} 个字符。");
    }
}
