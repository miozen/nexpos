using System.Windows;
using System.Windows.Media;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 星云统一原生确认弹窗（替代系统原生 MessageBox.Show，确保圆角、色板与按钮风格全局一致）。
/// </summary>
public partial class NebulaConfirmDialog : Window
{
    public NebulaConfirmDialog(string title, string message, string confirmText = "确认", bool isDanger = false)
    {
        InitializeComponent();
        Title = title;
        HeadingText.Text = title;
        BodyText.Text = message;
        ConfirmButton.Content = confirmText;

        if (isDanger)
        {
            AccentBar.Background = (Brush)FindResource("DangerBrush");
            ConfirmButton.Style = (Style)FindResource("DangerButton");
        }
    }

    public static bool Confirm(Window? owner, string title, string message, string confirmText = "确认", bool isDanger = false)
    {
        var dialog = new NebulaConfirmDialog(title, message, confirmText, isDanger);
        if (owner is not null)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
