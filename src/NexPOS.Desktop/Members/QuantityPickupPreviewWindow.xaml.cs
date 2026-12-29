using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class QuantityPickupPreviewWindow : Window
{
    public QuantityPickupPreviewWindow(QuantityPickupPreviewDto preview)
    {
        InitializeComponent();
        PreviewGrid.ItemsSource = preview.Lines;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
