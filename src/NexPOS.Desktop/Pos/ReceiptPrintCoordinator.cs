using Microsoft.Extensions.Logging;
using NexPOS.Application.Finance;
using NexPOS.Application.Pos;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 小票打印协调：结算后自动打印、重打（不开钱箱）、手动开钱箱三条入口。
/// 对齐旧版 PosPrinterService + OmsOrderController 触发约定（P3 映射清单 #21/#23）：
/// - 结算后打印：openDrawer = 配置开箱 && 本次有现金支付；
/// - 重打：固定 openDrawer=false（旧版 :37-39 刻意约定）；
/// - 自动打印关闭时（autoPrint=false）不打印，但仍保留字节构建能力。
/// 真机外设验收延后（D-027 #9）：无打印机/发送失败一律降级为告警日志，绝不阻断结算主流程。
/// </summary>
public sealed class ReceiptPrintCoordinator
{
    private readonly OrderQueryService _orderQuery;
    private readonly ILogger<ReceiptPrintCoordinator> _logger;

    public ReceiptPrintCoordinator(OrderQueryService orderQuery, ILogger<ReceiptPrintCoordinator> logger)
    {
        _orderQuery = orderQuery;
        _logger = logger;
    }

    /// <summary>
    /// 结算后自动打印：尊重配置 autoPrint；仅当配置 openCashDrawer && 本次有现金支付才开钱箱
    /// （旧版 OmsOrderController :102-109 hasCashPayment 判定）。
    /// 返回是否真正发送到打印机（未开启自动打印/无打印机/失败返回 false）。
    /// </summary>
    public Task<bool> PrintAfterCheckoutAsync(string orderNo, bool hasCashPayment)
        => PrintInternalAsync(orderNo, hasCashPayment, respectAutoPrint: true);

    /// <summary>订单重打：不受 autoPrint 开关限制，但始终不开钱箱（旧版 :37-39）。</summary>
    public Task<bool> ReprintAsync(string orderNo)
        => PrintInternalAsync(orderNo, hasCashPayment: false, respectAutoPrint: false);

    /// <summary>打印交接班对账单（不开钱箱；无默认打印机时降级返回 false）。</summary>
    public bool PrintShiftHandover(ShiftHandoverDto dto)
    {
        try
        {
            var printer = WindowsRawPrinterService.GetDefaultPrinterName();
            if (string.IsNullOrWhiteSpace(printer))
            {
                _logger.LogWarning("未检测到默认打印机，跳过交接班对账单打印。");
                return false;
            }

            var bytes = ReceiptBuilder.BuildShiftHandover(dto);
            var written = WindowsRawPrinterService.SendRawBytes(printer, bytes, "WanxiangPOS-ShiftHandover");
            _logger.LogInformation("交接班对账单已发送 Printer={Printer} Written={Written}/{Total}",
                printer, written, bytes.Length);
            return written == bytes.Length;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "交接班对账单打印失败，已降级跳过。");
            return false;
        }
    }

    /// <summary>异步打印交接班对账单（离线程执行 Win32 Spooler，不阻塞 UI 线程）。</summary>
    public Task<bool> PrintShiftHandoverAsync(ShiftHandoverDto dto)
        => Task.Run(() => PrintShiftHandover(dto));

    /// <summary>手动开钱箱（旧版 :193-203），失败降级为告警。</summary>
    public bool OpenCashDrawer()
    {
        try
        {
            var printer = WindowsRawPrinterService.GetDefaultPrinterName();
            if (string.IsNullOrWhiteSpace(printer))
            {
                _logger.LogWarning("未检测到默认打印机，跳过手动开钱箱。");
                return false;
            }

            var bytes = ReceiptBuilder.BuildOpenCashDrawerOnly();
            var written = WindowsRawPrinterService.SendRawBytes(printer, bytes, "WanxiangPOS-CashDrawer");
            _logger.LogInformation("手动开钱箱指令已发送 Printer={Printer} Written={Written}/{Total}",
                printer, written, bytes.Length);
            return written == bytes.Length;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "手动开钱箱失败，已降级跳过。");
            return false;
        }
    }

    /// <summary>异步手动开钱箱（离线程执行 Win32 Spooler，避免脱机打印机冻结收银台）。</summary>
    public Task<bool> OpenCashDrawerAsync()
        => Task.Run(OpenCashDrawer);

    private async Task<bool> PrintInternalAsync(
        string orderNo, bool hasCashPayment, bool respectAutoPrint)
    {
        try
        {
            var receipt = await _orderQuery.BuildReceiptAsync(orderNo).ConfigureAwait(false);
            if (receipt is null)
            {
                _logger.LogWarning("小票打印跳过：订单不存在 OrderNo={OrderNo}", orderNo);
                return false;
            }

            // 结算后自动打印尊重 autoPrint；重打（respectAutoPrint=false）忽略开关。
            if (respectAutoPrint && !receipt.AutoPrint)
            {
                _logger.LogInformation("小票自动打印已关闭，跳过 OrderNo={OrderNo}", orderNo);
                return false;
            }

            // 仅配置开启开钱箱且本次有现金支付才写开箱指令；重打 hasCashPayment=false 恒不开箱。
            var openDrawer = receipt.OpenCashDrawer && hasCashPayment;
            var bytes = ReceiptBuilder.Build(receipt, openDrawer);

            // STAB-08: Win32 Spooler P/Invoke 统一在线程池执行，避免脱机打印机阻塞 WPF UI 线程
            return await Task.Run(() =>
            {
                var printer = WindowsRawPrinterService.GetDefaultPrinterName();
                if (string.IsNullOrWhiteSpace(printer))
                {
                    _logger.LogWarning("未检测到默认打印机，小票仅构建未发送 OrderNo={OrderNo} Bytes={Bytes}",
                        orderNo, bytes.Length);
                    return false;
                }

                var written = WindowsRawPrinterService.SendRawBytes(printer, bytes);
                _logger.LogInformation("小票已发送 OrderNo={OrderNo} Printer={Printer} Written={Written}/{Total}",
                    orderNo, printer, written, bytes.Length);
                return written == bytes.Length;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 真机验收延后：打印失败绝不阻断结算/GUI。
            _logger.LogWarning(ex, "小票打印失败，已降级跳过 OrderNo={OrderNo}", orderNo);
            return false;
        }
    }
}
