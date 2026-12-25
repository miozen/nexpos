using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NexPOS.Desktop.Controls;

public enum FeedbackLevel
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// 分级非阻塞反馈条（UI-020）：区分普通成功（自动收起）、业务警告与重要错误。
/// </summary>
public partial class FeedbackBanner : UserControl
{
    private readonly DispatcherTimer _autoHideTimer;

    public FeedbackBanner()
    {
        InitializeComponent();
        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            Visibility = Visibility.Collapsed;
        };
        Unloaded += (_, _) => _autoHideTimer.Stop();
    }

    public void Show(FeedbackLevel level, string message, bool? autoHide = null)
    {
        _autoHideTimer.Stop();
        MessageText.Text = message;

        TimeSpan duration;
        switch (level)
        {
            case FeedbackLevel.Success:
                TagText.Text = "[成功]";
                TagText.Foreground = BrushFrom("#059669");
                MessageText.Foreground = BrushFrom("#065F46");
                RootBorder.Background = BrushFrom("#ECFDF5");
                RootBorder.BorderBrush = BrushFrom("#A7F3D0");
                duration = TimeSpan.FromSeconds(2.8);
                break;
            case FeedbackLevel.Warning:
                TagText.Text = "[警告]";
                TagText.Foreground = BrushFrom("#D97706");
                MessageText.Foreground = BrushFrom("#92400E");
                RootBorder.Background = BrushFrom("#FFFBEB");
                RootBorder.BorderBrush = BrushFrom("#FDE68A");
                duration = TimeSpan.FromSeconds(4.5);
                break;
            case FeedbackLevel.Error:
                TagText.Text = "[错误]";
                TagText.Foreground = BrushFrom("#DC2626");
                MessageText.Foreground = BrushFrom("#991B1B");
                RootBorder.Background = BrushFrom("#FEF2F2");
                RootBorder.BorderBrush = BrushFrom("#FECACA");
                duration = TimeSpan.FromSeconds(6.5);
                break;
            default:
                TagText.Text = "[提示]";
                TagText.Foreground = BrushFrom("#667EEA");
                MessageText.Foreground = BrushFrom("#312E81");
                RootBorder.Background = BrushFrom("#EEF0FD");
                RootBorder.BorderBrush = BrushFrom("#C7D2FE");
                duration = TimeSpan.FromSeconds(2.8);
                break;
        }

        Visibility = Visibility.Visible;
        // 默认按重要程度自动关闭（Info/Success 2.8s、Warning 4.5s、Error 6.5s），显式传 false 时常驻
        if (autoHide ?? true)
        {
            _autoHideTimer.Interval = duration;
            _autoHideTimer.Start();
        }
    }

    public void Hide()
    {
        _autoHideTimer.Stop();
        Visibility = Visibility.Collapsed;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private static SolidColorBrush BrushFrom(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
