using System.Globalization;
using System.IO;
using System.Text;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;

namespace NexPOS.Desktop.Pos;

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

        // 段1：店名抬头（居中 + 粗体 + 大字 + 空行留白，避免与下方单号贴太近）
        ms.Write(AlignCenter);
        ms.Write(BoldOn);
        ms.Write(FontLarge);
        WriteLine(ms, gbk, model.Header);
        ms.Write(FontNormal);
        ms.Write(BoldOff);
        WriteLine(ms, gbk, string.Empty);

        // 段2：欢迎语 + 单号时间
        if (!string.IsNullOrWhiteSpace(model.WelcomeText))
        {
            WriteLine(ms, gbk, model.WelcomeText);
        }
        ms.Write(AlignLeft);
        var displayTime = model.PaymentTime.Kind == DateTimeKind.Utc
            ? model.PaymentTime.ToLocalTime()
            : model.PaymentTime;
        WriteLine(ms, gbk, $"单号: {model.OrderNo}");
        WriteLine(ms, gbk, $"时间: {displayTime:yyyy-MM-dd HH:mm:ss}");
        WriteLine(ms, gbk, Separator);

        // 段3：5 列商品表头 + 明细（方案 A：智能去尾零 + 7/7/4/6/8 列宽 + 动态借位防粘连，保证 58mm ≤ 32 字节不折行）
        WriteLine(ms, gbk, FormatColumns(gbk, ("原价", 7, false), ("现价", 7, false), ("数量", 4, false), ("优惠", 6, false), ("小计", 8, true)));
        foreach (var line in model.Lines)
        {
            var origPrice = line.OriginalPrice ?? line.Price;
            var lineDiscount = Math.Max(0m, (origPrice - line.Price) * line.Quantity);
            WriteLine(ms, gbk, line.Name);
            WriteLine(ms, gbk, FormatColumnsAdaptive(gbk,
                (CompactMoney(origPrice), 7, false),
                (CompactMoney(line.Price), 7, false),
                ($"x{line.Quantity:0.###}", 4, false),
                (CompactMoney(lineDiscount), 6, false),
                (CompactMoney(line.SubTotal), 8, true)));
        }
        WriteLine(ms, gbk, Separator);

        // 段4：价款汇总区（两列均左对齐：左列占16字节，右列从第17字节起上下对齐）
        var totalQty = model.Lines.Sum(x => x.Quantity);
        var totalDiscount = model.PrivilegeAmount + model.CouponDeduct + model.VoucherDeduct;
        WriteLine(ms, gbk, FormatColumns(gbk, ($"总价: {Money(model.RetailAmount)}", 16, false), ($"件数: {totalQty:0.###}", 16, false)));
        WriteLine(ms, gbk, FormatColumns(gbk, ($"优惠: {Money(totalDiscount)}", 16, false), ($"抹零: {Money(model.ManualDeduct)}", 16, false)));

        // 段5：应收（正常字号加粗，不再放大）
        ms.Write(AlignLeft);
        ms.Write(FontNormal);
        ms.Write(BoldOn);
        WriteLine(ms, gbk, $"应收: {Money(model.FinalPayAmount)}");
        ms.Write(BoldOff);
        WriteLine(ms, gbk, Separator);

        // 段6：实际付款方式与资产抵扣明细
        foreach (var pay in model.Payments)
        {
            WriteLine(ms, gbk, $"{pay.Name}: {Money(pay.Amount)}");
        }
        if (model.CouponDeduct > 0m)
        {
            WriteLine(ms, gbk, $"会员扣券: {Money(model.CouponDeduct)}");
        }
        if (model.VoucherDeduct > 0m)
        {
            var vSuffix = model.VoucherCount > 0 ? $" ({model.VoucherCount}张)" : string.Empty;
            WriteLine(ms, gbk, $"满减抵扣: {Money(model.VoucherDeduct)}{vSuffix}");
        }

        // 段7：找零（仅现金溢付展示）
        if (model.ChangeAmount > 0m)
        {
            WriteLine(ms, gbk, $"找零: {Money(model.ChangeAmount)}");
        }

        // 段7.5：会员资产余额信息
        if (!string.IsNullOrWhiteSpace(model.MemberName))
        {
            WriteLine(ms, gbk, Separator);
            WriteLine(ms, gbk, $"会员姓名: {model.MemberName}");
            if (model.MemberBalance.HasValue)
            {
                WriteLine(ms, gbk, $"会员余额: {Money(model.MemberBalance.Value)}");
            }
            if (model.MemberCouponBalance.HasValue)
            {
                WriteLine(ms, gbk, $"会员券余额: {Money(model.MemberCouponBalance.Value)}");
            }
        }

        // 段8/9：门店信息（热线/地址）
        WriteLine(ms, gbk, Separator);
        if (!string.IsNullOrWhiteSpace(model.Phone))
        {
            WriteLine(ms, gbk, $"门店热线: {model.Phone}");
        }
        if (!string.IsNullOrWhiteSpace(model.Address))
        {
            WriteLine(ms, gbk, $"门店地址: {model.Address}");
        }

        // 段10：脚注（显式配置，留空则不打印）+ 可配置走纸行数 + 切纸
        if (!string.IsNullOrWhiteSpace(model.FooterText))
        {
            WriteLine(ms, gbk, string.Empty);
            ms.Write(AlignCenter);
            WriteLine(ms, gbk, model.FooterText.Trim());
        }
        var feedLines = Math.Clamp(model.FeedLines, 0, 10);
        for (var i = 0; i < feedLines; i++)
        {
            WriteLine(ms, gbk, string.Empty);
        }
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

    /// <summary>构建交接班对账单 ESC/POS 热敏小票字节。</summary>
    public static byte[] BuildShiftHandover(ShiftHandoverDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var gbk = Encoding.GetEncoding("GBK");
        using var ms = new MemoryStream();
        ms.Write(Init);

        ms.Write(AlignCenter);
        ms.Write(BoldOn);
        ms.Write(FontLarge);
        WriteLine(ms, gbk, "门店交接班对账单");
        ms.Write(FontNormal);
        ms.Write(BoldOff);
        ms.Write(AlignLeft);

        WriteLine(ms, gbk, $"当班收银员: {dto.CashierName}");
        WriteLine(ms, gbk, $"开始: {dto.ShiftStartTime:yyyy-MM-dd HH:mm}");
        WriteLine(ms, gbk, $"截止: {dto.ShiftEndTime:yyyy-MM-dd HH:mm}");
        WriteLine(ms, gbk, $"有效订单: {dto.OrderCount} 笔");
        WriteLine(ms, gbk, Separator);

        WriteLine(ms, gbk, $"现金支付:   {Money(dto.CashPay)}");
        WriteLine(ms, gbk, $"聚合扫码:   {Money(dto.ScanPay)}");
        foreach (var ch in dto.ScanPayBreakdown)
        {
            WriteLine(ms, gbk, $"  - {ch.ChannelName}: {Money(ch.Amount)}");
        }
        WriteLine(ms, gbk, $"会员余额:   {Money(dto.BalancePay)}");
        WriteLine(ms, gbk, Separator);

        WriteLine(ms, gbk, $"全渠道实收: {Money(dto.GrossReceived)}");
        WriteLine(ms, gbk, $"售后退款:  -{Money(dto.RefundAmount)}");
        ms.Write(BoldOn);
        WriteLine(ms, gbk, $"净收总额:   {Money(dto.NetIncome)}");
        ms.Write(BoldOff);
        WriteLine(ms, gbk, Separator);

        WriteLine(ms, gbk, $"会员券核销: {Money(dto.MemberCouponPay)}");
        WriteLine(ms, gbk, $"满减券抵扣: {Money(dto.VoucherDiscount)} ({dto.VoucherCount}张)");
        WriteLine(ms, gbk, $"店铺免券让利: {Money(dto.WaivedCouponAmount)}");
        WriteLine(ms, gbk, $"手工整单优惠: {Money(dto.ManualDiscount)}");
        WriteLine(ms, gbk, Separator);

        ms.Write(AlignCenter);
        WriteLine(ms, gbk, $"打印时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        WriteLine(ms, gbk, "收银员签字: ______________");
        WriteLine(ms, gbk, string.Empty);
        ms.Write(CutPaper);
        return ms.ToArray();
    }

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>明细区紧凑金额：整数去 .00，一位小数去末 0，两位小数完整保留。</summary>
    private static string CompactMoney(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// 58mm（32 字节）自适应 5 列对齐：
    /// 优先按预设列宽对齐；若某列撑满列宽导致右侧无空隙，则强制保留至少 1 格空格并向后续宽裕列借位压缩，
    /// 确保高价 4~5 位数商品既不粘连也不超 32 字节折行。
    /// </summary>
    private static string FormatColumnsAdaptive(Encoding gbk, params (string Text, int Width, bool RightAlign)[] cols)
    {
        var totalWidth = cols.Sum(c => c.Width);
        var lengths = cols.Select(c => gbk.GetByteCount(c.Text)).ToArray();

        // 计算每列实际需占宽（非最后一列至少留 1 格间隙，即 len + 1）
        var desired = new int[cols.Length];
        for (var i = 0; i < cols.Length; i++)
        {
            var minRequired = i < cols.Length - 1 ? lengths[i] + 1 : lengths[i];
            desired[i] = Math.Max(cols[i].Width, minRequired);
        }

        // 若总宽超出 32 字节，从宽裕列（desired > minRequired）逐格回收多余空白
        var overflow = desired.Sum() - totalWidth;
        while (overflow > 0)
        {
            var shrunk = false;
            for (var i = 0; i < cols.Length && overflow > 0; i++)
            {
                var minRequired = i < cols.Length - 1 ? lengths[i] + 1 : lengths[i];
                if (desired[i] > minRequired)
                {
                    desired[i]--;
                    overflow--;
                    shrunk = true;
                }
            }
            if (!shrunk) break;
        }

        var sb = new StringBuilder(36);
        for (var i = 0; i < cols.Length; i++)
        {
            var pad = Math.Max(0, desired[i] - lengths[i]);
            if (cols[i].RightAlign)
            {
                sb.Append(' ', pad).Append(cols[i].Text);
            }
            else
            {
                sb.Append(cols[i].Text).Append(' ', pad);
            }
        }
        return sb.ToString();
    }

    private static string FormatColumns(Encoding gbk, params (string Text, int Width, bool RightAlign)[] cols)
    {
        var sb = new StringBuilder(36);
        foreach (var (text, width, rightAlign) in cols)
        {
            var byteLen = gbk.GetByteCount(text);
            var pad = Math.Max(0, width - byteLen);
            if (rightAlign)
            {
                sb.Append(' ', pad).Append(text);
            }
            else
            {
                sb.Append(text).Append(' ', pad);
            }
        }
        return sb.ToString();
    }

    private static string FormatTwoColumns(Encoding gbk, string left, string right, int totalWidth = 32)
    {
        var leftBytes = gbk.GetByteCount(left);
        var rightBytes = gbk.GetByteCount(right);
        var pad = Math.Max(1, totalWidth - leftBytes - rightBytes);
        return left + new string(' ', pad) + right;
    }

    private static void WriteLine(Stream stream, Encoding encoding, string text)
    {
        var bytes = encoding.GetBytes(text + "\n");
        stream.Write(bytes, 0, bytes.Length);
    }
}
