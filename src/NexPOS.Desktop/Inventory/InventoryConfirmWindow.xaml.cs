using System.Windows;
using System.Windows.Media;

namespace NexPOS.Desktop.Inventory;

/// <summary>替代 Element-Plus ElMessageBox.confirm，保留旧版自定义标题与按钮文案。</summary>
public partial class InventoryConfirmWindow : Window
{
    public InventoryConfirmWindow(string title, string message, string okText, string cancelText, bool danger = false)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        OkButton.Content = okText;
        CancelButton.Content = cancelText;
        OkButton.Background = danger
            ? new SolidColorBrush(Color.FromRgb(220, 38, 38))
            : new SolidColorBrush(Color.FromRgb(37, 99, 235));
        OkButton.Foreground = Brushes.White;
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
