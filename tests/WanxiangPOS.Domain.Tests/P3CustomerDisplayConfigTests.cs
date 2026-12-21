using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Domain.System;
using Xunit;

namespace WanxiangPOS.Domain.Tests;

/// <summary>
/// P3 客显配置四项测试（D-027 #6）：默认值、更新校验、paymentCodes 归一化与去重。
/// </summary>
public sealed class P3CustomerDisplayConfigTests
{
    [Fact]
    public void CreateDefault_HasLegacyFourFields()
    {
        var config = CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);

        Assert.Equal(CustomerDisplayConfig.SingletonId, config.Id);
        Assert.Equal("欢迎光临", config.WelcomeText);
        Assert.False(string.IsNullOrWhiteSpace(config.PromoThreshold));
        Assert.Contains("|", config.PromoTemplate); // 轮播模板多条
        Assert.Equal("CASH,BALANCE,AGGREGATE", config.PaymentCodes);
    }

    [Fact]
    public void Update_PersistsAllFourFields_AndNormalizesPaymentCodes()
    {
        var config = CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
        config.Update(
            welcomeText: "  欢迎惠顾  ",
            promoThreshold: "满100减10",
            promoTemplate: "促销一|促销二|促销三",
            paymentCodes: "cash, wechat, CASH, aggregate",
            DateTime.UtcNow);

        Assert.Equal("欢迎惠顾", config.WelcomeText);
        Assert.Equal("满100减10", config.PromoThreshold);
        Assert.Equal("促销一|促销二|促销三", config.PromoTemplate);
        // 未知 WECHAT 被过滤（非支付方式 code），CASH 去重，显式大写
        Assert.Equal("CASH,AGGREGATE", config.PaymentCodes);
    }

    [Fact]
    public void Update_EmptyPaymentCodes_FallsBackToAll()
    {
        var config = CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
        config.Update("欢迎", "", "", "   ", DateTime.UtcNow);
        Assert.Equal("CASH,BALANCE,AGGREGATE", config.PaymentCodes);
        Assert.Equal(string.Empty, config.PromoThreshold);
    }

    [Fact]
    public void Update_RejectsInvalidPaymentCodes()
    {
        var config = CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
        var ex = Assert.Throws<BusinessException>(() => config.Update("欢迎", "", "", "WECHAT,ALIPAY", DateTime.UtcNow));
        Assert.Equal(BizErrorCode.ValidationFailed, ex.ErrorCode);
    }

    [Fact]
    public void Update_RejectsOverLengthWelcomeText()
    {
        var config = CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
        var ex = Assert.Throws<BusinessException>(() =>
            config.Update(new string('x', 200), "", "", "CASH", DateTime.UtcNow));
        Assert.Equal(BizErrorCode.ValidationFailed, ex.ErrorCode);
    }
}
