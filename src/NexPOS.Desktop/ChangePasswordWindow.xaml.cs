using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop;

public partial class ChangePasswordWindow : Window
{
    private readonly AuthenticationService _authenticationService;
    private readonly long _userId;
    private bool _isSaving;

    public ChangePasswordWindow(AuthenticationService authenticationService, long userId, bool forced)
    {
        InitializeComponent();
        _authenticationService = authenticationService;
        _userId = userId;

        HintText.Text = forced
            ? "首次登录或密码重置后必须修改密码，可使用任意字符，长度 1 到 128 位。"
            : "新密码可使用任意字符，长度 1 到 128 位。";
        CancelButton.Visibility = forced ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.IsCancel = !forced;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        ErrorText.Text = string.Empty;
        var current = CurrentPasswordBox.Password;
        var newPassword = NewPasswordBox.Password;
        var confirm = ConfirmPasswordBox.Password;

        if (!string.Equals(newPassword, confirm, StringComparison.Ordinal))
        {
            ErrorText.Text = "两次输入的新密码不一致。";
            return;
        }

        _isSaving = true;
        SaveButton.IsEnabled = false;
        try
        {
            await _authenticationService.ChangeOwnPasswordAsync(_userId, current, newPassword);
            DialogResult = true;
            Close();
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"修改密码失败：{ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
