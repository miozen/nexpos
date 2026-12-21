using System.Windows;

namespace NexPOS.Desktop;

public partial class PasswordResetWindow : Window
{
    public PasswordResetWindow(string displayName)
    {
        InitializeComponent();
        TargetText.Text = $"为「{displayName}」重置密码";
    }

    public string Password => NewPasswordBox.Password;

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (!string.Equals(Password, ConfirmPasswordBox.Password, StringComparison.Ordinal))
        {
            ErrorText.Text = "两次输入的密码不一致。";
            return;
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            ErrorText.Text = "请输入新密码。";
            return;
        }

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
