using System.Diagnostics;
using System.Windows.Input;

namespace WanxiangPOS.Desktop.Pos;

/// <summary>
/// 扫码枪键盘模拟输入协调器：1:1 复刻旧版 useScanner.js。
/// 两次按键间隔 &gt; 50ms 视为人工输入清空缓冲；Enter 时缓冲 &gt; 3 视为扫码，否则视为结算语义。
/// 焦点在输入控件且有内容时不拦截，交由组件自身 Enter 逻辑。
/// </summary>
public sealed class ScannerInputCoordinator
{
    private const int InterKeyThresholdMs = 50;
    private const int MinScanLength = 4;

    private string _buffer = string.Empty;
    private long _lastKeyTicks;
    private bool _enabled;

    /// <summary>扫码完成回调（barcode）。</summary>
    public event Action<string>? ScanReceived;
    /// <summary>空缓冲回车回调（结算语义）。</summary>
    public event Action? EnterWithEmptyBuffer;

    private string Buffer
    {
        get => _buffer;
        set => _buffer = value;
    }

    public void Start() => _enabled = true;
    public void Stop() => _enabled = false;

    /// <summary>在窗口 PreviewKeyDown 中调用。</summary>
    public void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_enabled || e.Handled)
        {
            return;
        }

        // Esc 控制权交还 WPF 弹窗，不拦截（旧版 useScanner.js:23-24）
        if (e.Key == Key.Escape)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            var buffer = Buffer;
            if (buffer.Length >= MinScanLength)
            {
                e.Handled = true;
                ScanReceived?.Invoke(buffer);
                Buffer = string.Empty;
                _lastKeyTicks = 0;
            }
            else
            {
                // 空/短 buffer：结算语义；不拦截，让结算按钮默认行为处理
                EnterWithEmptyBuffer?.Invoke();
            }

            Buffer = string.Empty;
            _lastKeyTicks = 0;
            return;
        }

        // 仅可见单字符入缓冲（旧版 :48-50）
        var now = Stopwatch.GetTimestamp();
        var elapsedMs = _lastKeyTicks == 0
            ? 0
            : (now - _lastKeyTicks) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs > InterKeyThresholdMs)
        {
            Buffer = string.Empty;
        }

        _lastKeyTicks = now;
        var ch = KeyToChar(e.Key, Keyboard.Modifiers);
        if (ch is not null)
        {
            Buffer += ch.Value;
        }
    }

    public void Reset()
    {
        Buffer = string.Empty;
        _lastKeyTicks = 0;
    }

    private static char? KeyToChar(Key key, ModifierKeys modifiers)
    {
        if (key >= Key.D0 && key <= Key.D9)
        {
            return (char)('0' + (key - Key.D0));
        }

        if (key >= Key.NumPad0 && key <= Key.NumPad9)
        {
            return (char)('0' + (key - Key.NumPad0));
        }

        if (key >= Key.A && key <= Key.Z)
        {
            var c = (char)('A' + (key - Key.A));
            return modifiers.HasFlag(ModifierKeys.Shift) ? c : char.ToLowerInvariant(c);
        }

        return key switch
        {
            Key.OemMinus or Key.Subtract => '-',
            Key.OemPeriod or Key.Decimal => '.',
            Key.Space => ' ',
            _ => null
        };
    }
}
