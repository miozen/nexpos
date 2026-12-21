using NexPOS.Domain.Goods;
using NexPOS.Domain.Shared;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class P22GoodsDomainRulesTests
{
    [Fact]
    public void Product_Create_AndUpdate_RoundMoneyAndRejectNegative()
    {
        var product = Product.Create(
            null, null, " 6901234567890 ", "  可口可乐 ",
            2.345m, 3.456m, " 瓶 ", "500ml", null,
            true, false, DateTime.UtcNow);

        Assert.Equal("6901234567890", product.Barcode);
        Assert.Equal("可口可乐", product.Name);
        Assert.Equal(2.35m, product.PurchasePrice);
        Assert.Equal(3.46m, product.SalePrice);
        Assert.Equal("瓶", product.Unit);
        Assert.Equal(StatusSale(), product.Status);

        var negative = Assert.Throws<BusinessException>(() => Product.Create(
            null, null, "x", "y", -1m, 3m, null, null, null, true, false, DateTime.UtcNow));
        Assert.Equal(BizErrorCode.ValidationFailed, negative.ErrorCode);

        var emptyBarcode = Assert.Throws<BusinessException>(() => Product.Create(
            null, null, "  ", "y", 1m, 3m, null, null, null, true, false, DateTime.UtcNow));
        Assert.Equal(BizErrorCode.ValidationFailed, emptyBarcode.ErrorCode);
    }

    [Fact]
    public void Product_SetStatus_OnlyAllowsSaleOrDisabled()
    {
        var product = Product.Create(null, null, "b", "n", 1m, 2m, null, null, null, true, false, DateTime.UtcNow);
        product.SetStatus(Product.StatusDisabled, DateTime.UtcNow);
        Assert.Equal(Product.StatusDisabled, product.Status);

        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => product.SetStatus("UNKNOWN", DateTime.UtcNow)).ErrorCode);
    }

    [Fact]
    public void ProductBrand_AndCategory_ValidateLengths()
    {
        var brand = ProductBrand.Create("  品牌A  ", "assets/a.png", "描述", DateTime.UtcNow);
        Assert.Equal("品牌A", brand.Name);
        Assert.Equal("assets/a.png", brand.Logo);
        Assert.Throws<BusinessException>(() => ProductBrand.Create(new string('x', 17), null, null, DateTime.UtcNow));

        var category = ProductCategory.Create(ProductCategory.RootParentId, "  饮料  ", "assets/c.png", DateTime.UtcNow);
        Assert.Equal(0, category.ParentId);
        Assert.Equal("饮料", category.Name);
        Assert.Throws<BusinessException>(() => ProductCategory.Create(-1, "x", null, DateTime.UtcNow));
    }

    [Fact]
    public void ProductCombo_RejectsSelfAndInvalidQty()
    {
        Assert.Throws<BusinessException>(() => ProductCombo.Create(1, 1, 1, DateTime.UtcNow));
        Assert.Equal(
            BizErrorCode.InvalidCombo,
            Assert.Throws<BusinessException>(() => ProductCombo.Create(1, 2, 0, DateTime.UtcNow)).ErrorCode);

        var combo = ProductCombo.Create(1, 2, 3, DateTime.UtcNow);
        Assert.Equal(3, combo.SubGoodsQty);
    }

    [Fact]
    public void SkuLevelPrice_NormalizesLevelAndRejectsNegative()
    {
        var price = SkuLevelPrice.Create(1, " vip1 ", 9.125m, 1.005m, DateTime.UtcNow);
        Assert.Equal("VIP1", price.LevelCode);
        Assert.Equal(9.13m, price.MemberPrice);
        Assert.Equal(1.01m, price.MemberCoupon);

        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => SkuLevelPrice.Create(1, "vip", -1m, 0m, DateTime.UtcNow)).ErrorCode);
    }

    [Fact]
    public void MemberLevel_CreateAndUpdate_NormalizeAndValidate()
    {
        var level = MemberLevel.Create(" ly_hg ", "  绿叶黄金 ", 3, true, DateTime.UtcNow);
        Assert.Equal("LY_HG", level.LevelCode);
        Assert.Equal("绿叶黄金", level.DisplayName);
        Assert.Equal(3, level.SortOrder);
        Assert.True(level.Enabled);

        level.SetEnabled(false, DateTime.UtcNow);
        Assert.False(level.Enabled);

        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => MemberLevel.Create("  ", "名称", 0, true, DateTime.UtcNow)).ErrorCode);
        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => MemberLevel.Create("VIP", "  ", 0, true, DateTime.UtcNow)).ErrorCode);
    }

    [Fact]
    public void ProductBrand_PricingPolicy_NormalizesOpenLevels()
    {
        var brand = ProductBrand.Create("绿叶", null, null, DateTime.UtcNow);
        Assert.False(brand.CouponEnabled);
        Assert.Empty(brand.GetOpenLevels());

        brand.SetPricingPolicy(true, " ly_hg, LY_VIP,ly_hg , ", DateTime.UtcNow);
        Assert.True(brand.CouponEnabled);
        Assert.Equal(new[] { "LY_HG", "LY_VIP" }, brand.GetOpenLevels());

        brand.SetPricingPolicy(false, null, DateTime.UtcNow);
        Assert.False(brand.CouponEnabled);
        Assert.Empty(brand.GetOpenLevels());

        Assert.Equal(
            BizErrorCode.ValidationFailed,
            Assert.Throws<BusinessException>(() => brand.SetPricingPolicy(true, new string('x', 33), DateTime.UtcNow)).ErrorCode);
    }

    [Fact]
    public void GoodsPermissionCodes_AreKnown()
    {
        Assert.True(NexPOS.Domain.System.PermissionCatalog.IsKnown(NexPOS.Domain.System.PermissionCatalog.GoodsView));
        Assert.True(NexPOS.Domain.System.PermissionCatalog.IsKnown(NexPOS.Domain.System.PermissionCatalog.GoodsEdit));
        Assert.Equal("查看商品资料", NexPOS.Domain.System.PermissionCatalog.GetDisplayName(NexPOS.Domain.System.PermissionCatalog.GoodsView));
    }

    private static string StatusSale() => Product.StatusSale;
}
