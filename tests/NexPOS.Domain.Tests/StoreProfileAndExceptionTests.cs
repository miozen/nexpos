using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class StoreProfileAndExceptionTests
{
    [Fact]
    public void StoreProfile_CreateDefault_UsesSingleStoreDefaults()
    {
        var now = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
        var profile = StoreProfile.CreateDefault(now);

        Assert.Equal("store-01", profile.StoreCode);
        Assert.Equal("绿叶超市蒙山店", profile.StoreName);
        Assert.Equal(0.00m, profile.CashFloatAmount);
        Assert.Equal(5.000m, profile.DefaultLowStockThreshold);
        Assert.Equal(now, profile.CreatedAtUtc);
    }

    [Fact]
    public void StoreProfile_UpdateProfile_NormalizesPrecisionAndGuardsNegatives()
    {
        var now = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
        var profile = StoreProfile.CreateDefault(now);

        profile.UpdateProfile("  万象总店  ", 100.455m, 3.3335m, now.AddMinutes(5));
        Assert.Equal("万象总店", profile.StoreName);
        Assert.Equal(100.46m, profile.CashFloatAmount);
        Assert.Equal(3.334m, profile.DefaultLowStockThreshold);

        var blankEx = Assert.Throws<BusinessException>(() => profile.UpdateProfile("   ", 10m, 1m, now));
        Assert.Equal(BizErrorCode.ValidationFailed, blankEx.ErrorCode);
        Assert.Equal("POS_VALIDATION_FAILED", blankEx.Code);

        Assert.Throws<BusinessException>(() => profile.UpdateProfile("门店", -0.01m, 1m, now));
        Assert.Throws<BusinessException>(() => profile.UpdateProfile("门店", 10m, -0.001m, now));
    }
}
