using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 点击即刻弹出的星云风格公式/口径说明按钮：
/// 点击外部空白、按 Esc、再次点击或超时（默认 12 秒）自动关闭。
/// </summary>
public partial class FormulaHelpButton : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(FormulaHelpButton),
            new PropertyMetadata("口径说明", OnContentChanged));

    public static readonly DependencyProperty HelpTextProperty =
        DependencyProperty.Register(nameof(HelpText), typeof(string), typeof(FormulaHelpButton),
            new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty AutoCloseSecondsProperty =
        DependencyProperty.Register(nameof(AutoCloseSeconds), typeof(int), typeof(FormulaHelpButton),
            new PropertyMetadata(12));

    private readonly DispatcherTimer _autoCloseTimer;

    public FormulaHelpButton()
    {
        InitializeComponent();
        _autoCloseTimer = new DispatcherTimer();
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            HelpPopup.IsOpen = false;
        };
        HelpPopup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HelpPopup.IsOpen = false;
            }
        };
        Unloaded += (_, _) => _autoCloseTimer.Stop();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string HelpText
    {
        get => (string)GetValue(HelpTextProperty);
        set => SetValue(HelpTextProperty, value);
    }

    public int AutoCloseSeconds
    {
        get => (int)GetValue(AutoCloseSecondsProperty);
        set => SetValue(AutoCloseSecondsProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FormulaHelpButton ctrl)
        {
            ctrl.PopupTitleText.Text = string.IsNullOrWhiteSpace(ctrl.Title) ? "口径说明" : ctrl.Title;
            ctrl.PopupBodyText.Text = ctrl.HelpText ?? string.Empty;
        }
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPopup.IsOpen)
        {
            HelpPopup.IsOpen = false;
            return;
        }

        PopupTitleText.Text = string.IsNullOrWhiteSpace(Title) ? "口径说明" : Title;
        PopupBodyText.Text = HelpText ?? string.Empty;
        HelpPopup.IsOpen = true;

        _autoCloseTimer.Stop();
        var sec = Math.Clamp(AutoCloseSeconds, 3, 60);
        _autoCloseTimer.Interval = TimeSpan.FromSeconds(sec);
        _autoCloseTimer.Start();
    }

    private void OnClosePopupClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        _autoCloseTimer.Stop();
    }
}
