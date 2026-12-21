using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop;

public partial class LoginWindow : Window
{
    private readonly AuthenticationService _authenticationService;
    private readonly CurrentUserSession _currentUser;
    private readonly Action _onAuthenticated;
    private bool _isSubmitting;

    public LoginWindow(
        AuthenticationService authenticationService,
        CurrentUserSession currentUser,
        Action onAuthenticated)
    {
        InitializeComponent();
        _authenticationService = authenticationService;
        _currentUser = currentUser;
        _onAuthenticated = onAuthenticated;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var accounts = await _authenticationService.ListLoginAccountsAsync();
            var usernames = accounts.Select(x => x.Username).ToList();
            UsernameBox.ItemsSource = usernames;
            if (usernames.Count > 0 && string.IsNullOrWhiteSpace(UsernameBox.Text))
            {
                UsernameBox.Text = usernames[0];
                PasswordBox.Focus();
            }
            else
            {
                UsernameBox.Focus();
            }
        }
        catch
        {
            UsernameBox.Focus();
        }
    }

    private async void OnLoginClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        _isSubmitting = true;
        ErrorText.Text = string.Empty;
        LoginButton.IsEnabled = false;
        LoginButton.Content = "正在验证...";
        LoadingBar.Visibility = Visibility.Visible;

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
                    PasswordBox.Focus();
                    return;
                }
            }

            _onAuthenticated();
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"登录失败：{ex.Message}";
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
        finally
        {
            _isSubmitting = false;
            LoginButton.IsEnabled = true;
            LoginButton.Content = "登录";
            LoadingBar.Visibility = Visibility.Collapsed;
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        System.Windows.Application.Current.Shutdown(0);
    }
}
