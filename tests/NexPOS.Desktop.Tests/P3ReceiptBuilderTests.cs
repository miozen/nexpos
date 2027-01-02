using System.Text;
using NexPOS.Application.Pos;
using NexPOS.Desktop.Pos;
using Xunit;

namespace NexPOS.Desktop.Tests;

/// <summary>
/// P3 小票 ESC/POS 构建测试：验证旧版指令集（尤其开钱箱 1B 70 00 3C FF）、
/// 票面 10 段结构、重打不开钱箱、GBK 中文编码。
/// </summary>
public sealed class P3ReceiptBuilderTests
{
    private static ReceiptModelDto BuildModel() => new(
        Header: "万象收银系统",
        Phone: "0755-12345678",
        Address: "深圳市南山区测试路1号",
        WelcomeText: "欢迎光临",
        FooterText: "谢谢惠顾",
        AutoPrint: true,
        OpenCashDrawer: true,
        OrderNo: "REQ2026120200010001",
        PaymentTime: new DateTime(2026, 12, 2, 10, 30, 0),
        Lines:
        [
            new ReceiptLineDto("矿泉水", 2m, 3m, 6m),
            new ReceiptLineDto("方便面", 1m, 12.5m, 12.5m)
        ],
        RetailAmount: 18.5m,
        PrivilegeAmount: 2m,
        ManualDeduct: 0.5m,
        CouponDeduct: 1m,
        VoucherDeduct: 5m,
        FinalPayAmount: 10m,
        Payments:
        [
            new ReceiptPaymentDto("现金支付", 20m, 10m)
        ],
        ChangeAmount: 10m);

    [Fact]
    public void Build_StartsWithLegacyInitAndDrawerCommand()
    {
        var bytes = ReceiptBuilder.Build(BuildModel(), openDrawerForCashPayment: true);

        // 旧版 EscPosUtil：INIT=1B 40，开钱箱=1B 70 00 3C FF（非 PoC3 的 19 FA）
        Assert.Equal(0x1B, bytes[0]);
        Assert.Equal(0x40, bytes[1]);
        Assert.Equal([0x1B, 0x70, 0x00, 0x3C, 0xFF], bytes[2..7]);
    }

    [Fact]
    public void Build_WithoutDrawer_HasNoCashDrawerCommand()
    {
        // 重打：openDrawerForCashPayment=false，字节中不得出现 ESC p 开箱序列。
        var bytes = ReceiptBuilder.Build(BuildModel(), openDrawerForCashPayment: false);

        Assert.Equal([0x1B, 0x40], bytes[0..2]);
        Assert.DoesNotContain(bytes, b => b == 0x70 && Array.IndexOf(bytes, b) == 2); // 第3字节非 0x70
        Assert.NotEqual((byte)0x70, bytes[2]); // INIT 后直接是对齐指令
    }

    [Fact]
    public void Build_GbkEncodesChinese_AndContainsReceiptFields()
    {
        var bytes = ReceiptBuilder.Build(BuildModel(), openDrawerForCashPayment: false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var text = Encoding.GetEncoding("GBK").GetString(bytes);

        Assert.Contains("万象收银系统", text);
        Assert.Contains("REQ2026120200010001", text);
        Assert.Contains("原价", text);
        Assert.Contains("矿泉水", text);
        Assert.Contains("方便面", text);
        Assert.Contains("总价:", text);
        Assert.Contains("优惠: 8.00", text);
        Assert.Contains("抹零:", text);
        Assert.Contains("应收: 10.00", text);
        Assert.Contains("满减抵扣: 5.00", text);
        Assert.Contains("找零: 10.00", text);
        Assert.Contains("门店地址: 深圳市南山区测试路1号", text);
        Assert.Contains("门店热线: 0755-12345678", text);
        Assert.Contains("谢谢惠顾", text);
        // 默认 4 行走纸 + 切纸指令
        Assert.EndsWith("\n\n\n\n\n", text[..^4]);
    }

    [Fact]
    public void Build_HighPriceFourDigits_NeverOverlapsOrExceeds32GbkBytes()
    {
        var model = BuildModel() with
        {
            Lines =
            [
                new ReceiptLineDto("高端护肤礼盒", 2m, 1290.5m, 2581m, 1590m),
                new ReceiptLineDto("极值小数商品", 1m, 1590.99m, 1590.99m, 1590.99m)
            ]
        };

        var bytes = ReceiptBuilder.Build(model, openDrawerForCashPayment: false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding("GBK");
        var text = gbk.GetString(bytes);

        Assert.Contains("1590   1290.5", text);
        Assert.Contains("1590.99 1590.99", text);
        // 验证两个商品的数据行均不超过 58mm 热敏纸 32 字节宽度
        var dataLines = text.Split('\n').Where(l => l.Contains("1590")).ToList();
        Assert.Equal(2, dataLines.Count);
        Assert.All(dataLines, line => Assert.True(gbk.GetByteCount(line) <= 32, $"行超 32 字节：{line} ({gbk.GetByteCount(line)})"));
    }

    [Fact]
    public void Build_EndsWithCutPaperCommand()
    {
        var bytes = ReceiptBuilder.Build(BuildModel(), openDrawerForCashPayment: false);
        // 切纸 1D 56 42 00 在尾部
        Assert.Equal([0x1D, 0x56, 0x42, 0x00], bytes[^4..]);
    }

    [Fact]
    public void BuildOpenCashDrawerOnly_ContainsOnlyInitAndDrawer()
    {
        var bytes = ReceiptBuilder.BuildOpenCashDrawerOnly();
        Assert.Equal([0x1B, 0x40, 0x1B, 0x70, 0x00, 0x3C, 0xFF], bytes);
    }

    [Fact]
    public void Build_OmitsChangeLine_WhenNoChange()
    {
        var model = BuildModel() with { ChangeAmount = 0m };
        var bytes = ReceiptBuilder.Build(model, openDrawerForCashPayment: false);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var text = Encoding.GetEncoding("GBK").GetString(bytes);
        Assert.DoesNotContain("找零:", text);
    }

    [Fact]
    public void LegacyEscPosConstants_MatchJavaUtil()
    {
        Assert.Equal([0x1B, 0x40], ReceiptBuilder.Init);
        Assert.Equal([0x1B, 0x61, 0x00], ReceiptBuilder.AlignLeft);
        Assert.Equal([0x1B, 0x61, 0x01], ReceiptBuilder.AlignCenter);
        Assert.Equal([0x1B, 0x61, 0x02], ReceiptBuilder.AlignRight);
        Assert.Equal([0x1B, 0x45, 0x01], ReceiptBuilder.BoldOn);
        Assert.Equal([0x1B, 0x45, 0x00], ReceiptBuilder.BoldOff);
        Assert.Equal([0x1D, 0x21, 0x00], ReceiptBuilder.FontNormal);
        Assert.Equal([0x1D, 0x21, 0x11], ReceiptBuilder.FontLarge);
    }
}
