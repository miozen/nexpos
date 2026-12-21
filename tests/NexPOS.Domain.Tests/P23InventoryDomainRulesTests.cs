using NexPOS.Domain.Goods;
using NexPOS.Domain.Inventory;
using NexPOS.Domain.Shared;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class P23InventoryDomainRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ApplyInbound_UsesWeightedAverageAndUpdatesLastPurchasePrice()
    {
        var product = CreateProduct();
        Assert.Equal(10m, product.ApplyInbound(2m, 10m, Now));
        Assert.Equal(2m, product.Stock);
        Assert.Equal(10m, product.LastPurchasePrice);

        // (10*2 + 13*3) / 5 = 11.8
        Assert.Equal(11.8m, product.ApplyInbound(3m, 13m, Now));
        Assert.Equal(5m, product.Stock);
        Assert.Equal(13m, product.LastPurchasePrice);
    }

    [Fact]
    public void ApplyInbound_RejectsNegativeQtyAndNegativePrice()
    {
        var product = CreateProduct();
        Assert.Equal(BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => product.ApplyInbound(0m, 1m, Now)).ErrorCode);
        Assert.Equal(BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => product.ApplyInbound(1m, -1m, Now)).ErrorCode);
    }

    [Fact]
    public void SetStockManually_KeepsAverageCostAndRejectsNegativeTarget()
    {
        var product = CreateProduct();
        product.ApplyInbound(2m, 10m, Now);
        product.SetStockManually(7.456m, Now);
        Assert.Equal(7.456m, product.Stock);
        Assert.Equal(10m, product.AvgCostPrice);

        Assert.Equal(BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => product.SetStockManually(-1m, Now)).ErrorCode);
    }

    [Fact]
    public void ApplyStockDelta_RejectsNegativeResult()
    {
        var product = CreateProduct();
        product.ApplyInbound(2m, 10m, Now);
        product.ApplyStockDelta(-2m, Now);
        Assert.Equal(0m, product.Stock);
        Assert.Equal(BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => product.ApplyStockDelta(-0.001m, Now)).ErrorCode);
    }

    [Theory]
    [InlineData("INBOUND", "RK")]
    [InlineData("CHECK", "PD")]
    [InlineData("OUTBOUND", "BS")]
    [InlineData("SALE", "XS-")]
    [InlineData("RETURN", "TH")]
    [InlineData("MEMBER_PICKUP", "MP-")]
    [InlineData("MEMBER_PICKUP_RETURN", "MPR-")]
    [InlineData("MANUAL", "SG")]
    public void InventoryDoc_PreservesLegacyPrefixes(string type, string prefix)
        => Assert.Equal(prefix, InventoryDoc.PrefixFor(type));

    [Fact]
    public void StockLog_CreatesSignedQuantityAndFixedPrecisionSnapshots()
    {
        var log = StockLog.Create(1, "测试商品", "6901", "CHECK", -2.345m, 7.456m,
            "PD20261201", "盘亏", "admin", 10.125m, -23.45m, Now);
        Assert.Equal(-2.345m, log.Quantity);
        Assert.Equal(7.456m, log.AfterQuantity);
        Assert.Equal(10.13m, log.CostPriceSnapshot);
        Assert.Equal(-23.45m, log.ImpactAmount);
    }

    [Fact]
    public void TurnoverSnapshot_RejectsNegativeCounts()
        => Assert.Equal(BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => TurnoverWarningSnapshot.Create(
                DateTime.Today, -1, 0, null, null, Now)).ErrorCode);

    private static Product CreateProduct()
        => Product.Create(null, null, "6901", "测试商品", 10m, 20m, "瓶", null, null, true, false, Now);
}
