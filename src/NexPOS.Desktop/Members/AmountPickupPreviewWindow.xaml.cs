using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class AmountPickupPreviewWindow : Window
{
    public AmountPickupPreviewWindow(AmountPickupPreviewDto preview)
    {
        InitializeComponent();

        GoodsAmountText.Text = $"¥{preview.GoodsAmount:N2}";
        RightDeductText.Text = $"¥{preview.RightDeductAmount:N2}";
        SupplementText.Text = $"¥{preview.SupplementAmount:N2}";
        RemainingAfterText.Text = $"¥{preview.RemainingAmountAfter:N2}";
        PreviewGrid.ItemsSource = preview.Lines;

        ConfirmButton.Content = preview.SupplementAmount > 0m ? "去收银补差" : "确认提货";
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
