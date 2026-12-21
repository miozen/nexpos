using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop;

public partial class LoginWindow : Window
{
    private readonly AuthenticationService _authenticationService;
    private readonly CurrentUserSession _currentUser;
    private readonly Action _onAuthenticated;

    public LoginWindow(
        AuthenticationService authenticationService,
        CurrentUserSession currentUser,
        Action onAuthenticated)
    {
        InitializeComponent();
        _authenticationService = authenticationService;
        _currentUser = currentUser;
        _onAuthenticated = onAuthenticated;
        UsernameBox.Focus();
    }

    private async void OnLoginClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        LoginButton.IsEnabled = false;
        try
        {
            var user = await _authenticationService.LoginAsync(UsernameBox.Text, PasswordBox.Password);
            if (user.MustChangePassword)
            {
                var changeWindow = new ChangePasswordWindow(_authenticationService, user.Id, forced: true)
                {
                    Owner = this
                };
                var changed = changeWindow.ShowDialog() == true;
                if (!changed)
                {
                    _authenticationService.Logout();
                    ErrorText.Text = "必须修改初始密码后才能进入系统。";
                    PasswordBox.Clear();
                    return;
                }
            }

            _onAuthenticated();
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
            PasswordBox.Clear();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"登录失败：{ex.Message}";
            PasswordBox.Clear();
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        System.Windows.Application.Current.Shutdown(0);
    }
}
