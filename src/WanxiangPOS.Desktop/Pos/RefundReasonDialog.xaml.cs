using System.Windows;

namespace WanxiangPOS.Desktop.Pos;

public partial class RefundReasonDialog : Window
{
    public string? Reason => string.IsNullOrWhiteSpace(ReasonBox.Text) ? null : ReasonBox.Text.Trim();

    public RefundReasonDialog()
    {
        InitializeComponent();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
