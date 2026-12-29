using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NexPOS.Desktop.Members;

public partial class TargetPlanCancelDialog : Window
{
    public string CancelReason => ReasonBox.Text.Trim();

    public TargetPlanCancelDialog(string planSummary)
    {
        InitializeComponent();
        PlanHeaderText.Text = planSummary;
        Loaded += (_, _) => ReasonBox.Focus();
    }

    private void OnReasonChanged(object sender, TextChangedEventArgs e)
    {
        ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(ReasonBox.Text);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ReasonBox.Text)) return;
        DialogResult = true;
    }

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
