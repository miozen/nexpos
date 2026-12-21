using System.Globalization;
using System.IO;
using System.Text;
using WanxiangPOS.Application.Pos;

namespace WanxiangPOS.Desktop.Pos;

/// <summary>
/// ESC/POS 小票字节构建：1:1 复刻旧版 EscPosUtil.java:9-32 指令与 PosPrinterService 票面。
/// 关键修正：开钱箱用旧版 ESC p 0 3C FF（PoC3 曾误用 1B 70 00 19 FA，迁移以旧版为准）。
/// </summary>
public static class ReceiptBuilder
{
    // 旧版 EscPosUtil.java 指令集
    public static readonly byte[] Init = [0x1B, 0x40];
    public static readonly byte[] AlignLeft = [0x1B, 0x61, 0x00];
    public static readonly byte[] AlignCenter = [0x1B, 0x61, 0x01];
    public static readonly byte[] AlignRight = [0x1B, 0x61, 0x02];
    public static readonly byte[] BoldOn = [0x1B, 0x45, 0x01];
    public static readonly byte[] BoldOff = [0x1B, 0x45, 0x00];
    public static readonly byte[] FontNormal = [0x1D, 0x21, 0x00];
    public static readonly byte[] FontLarge = [0x1D, 0x21, 0x11];
    /// <summary>ESC p m t1 t2：旧版 Pin 2, 60×2ms on, 255×2ms off。</summary>
    public static readonly byte[] OpenCashDrawer = [0x1B, 0x70, 0x00, 0x3C, 0xFF];
    public static readonly byte[] CutPaper = [0x1D, 0x56, 0x42, 0x00];

    private const string Separator = "--------------------------------";

    static ReceiptBuilder()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// 构建完整小票字节。openDrawerForCashPayment=true 且调用方判定有现金支付才写开箱指令；
    /// 重打传 false（旧版 :37-39 刻意约定）。
    /// </summary>
    public static byte[] Build(ReceiptModelDto model, bool openDrawerForCashPayment)
    {
        ArgumentNullException.ThrowIfNull(model);
        var gbk = Encoding.GetEncoding("GBK");
        using var ms = new MemoryStream();
        ms.Write(Init);
        if (openDrawerForCashPayment)
        {
            ms.Write(OpenCashDrawer);
        }

        // 段1：店名抬头（居中 + 粗体 + 大字）
        ms.Write(AlignCenter);
        ms.Write(BoldOn);
        ms.Write(FontLarge);
        WriteLine(ms, gbk, model.Header);
        ms.Write(FontNormal);
        ms.Write(BoldOff);

        // 段2：欢迎语 + 单号时间
        if (!string.IsNullOrWhiteSpace(model.WelcomeText))
        {
            WriteLine(ms, gbk, model.WelcomeText);
        }
        ms.Write(AlignLeft);
        WriteLine(ms, gbk, $"单号: {model.OrderNo}");
        WriteLine(ms, gbk, $"时间: {model.PaymentTime:yyyy-MM-dd HH:mm:ss}");
        WriteLine(ms, gbk, Separator);

        // 段3：明细逐行
        foreach (var line in model.Lines)
        {
            WriteLine(ms, gbk, $"{line.Name}  {line.Quantity:0.###} x {Money(line.Price)} = {Money(line.SubTotal)}");
        }
        WriteLine(ms, gbk, Separator);

        // 段4：总价/件数/优惠/抹零
        WriteLine(ms, gbk, $"原价合计: {Money(model.RetailAmount)}");
        WriteLine(ms, gbk, $"件数: {model.Lines.Sum(x => x.Quantity):0.###}");
        if (model.PrivilegeAmount > 0m)
        {
            WriteLine(ms, gbk, $"会员优惠: -{Money(model.PrivilegeAmount)}");
        }
        if (model.CouponDeduct > 0m)
        {
            WriteLine(ms, gbk, $"会员扣券: -{Money(model.CouponDeduct)}");
        }
        if (model.VoucherDeduct > 0m)
        {
            WriteLine(ms, gbk, $"满减抵扣: -{Money(model.VoucherDeduct)}");
        }
        if (model.ManualDeduct > 0m)
        {
            WriteLine(ms, gbk, $"整单抹零: -{Money(model.ManualDeduct)}");
        }

        // 段5：应收（粗体大字）
        ms.Write(AlignCenter);
        ms.Write(BoldOn);
        ms.Write(FontLarge);
        WriteLine(ms, gbk, $"应收: {Money(model.FinalPayAmount)}");
        ms.Write(FontNormal);
        ms.Write(BoldOff);

        // 段6：支付行
        ms.Write(AlignLeft);
        foreach (var pay in model.Payments)
        {
            WriteLine(ms, gbk, $"{pay.Name}: {Money(pay.Amount)}");
        }

        // 段7：找零（仅现金溢付展示）
        if (model.ChangeAmount > 0m)
        {
            WriteLine(ms, gbk, $"找零: {Money(model.ChangeAmount)}");
        }

        // 段8/9：门店信息（地址/电话）
        WriteLine(ms, gbk, Separator);
        if (!string.IsNullOrWhiteSpace(model.Address))
        {
            WriteLine(ms, gbk, $"地址: {model.Address}");
        }
        if (!string.IsNullOrWhiteSpace(model.Phone))
        {
            WriteLine(ms, gbk, $"电话: {model.Phone}");
        }

        // 段10：脚注
        ms.Write(AlignCenter);
        WriteLine(ms, gbk, string.IsNullOrWhiteSpace(model.FooterText) ? "谢谢惠顾，欢迎下次光临！" : model.FooterText);
        WriteLine(ms, gbk, string.Empty);
        ms.Write(CutPaper);
        return ms.ToArray();
    }

    /// <summary>仅开钱箱指令（手动开箱入口，旧版 :193-203）。</summary>
    public static byte[] BuildOpenCashDrawerOnly()
    {
        using var ms = new MemoryStream();
        ms.Write(Init);
        ms.Write(OpenCashDrawer);
        return ms.ToArray();
    }

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);

    private static void WriteLine(Stream stream, Encoding encoding, string text)
    {
        var bytes = encoding.GetBytes(text + "\n");
        stream.Write(bytes, 0, bytes.Length);
    }
}
