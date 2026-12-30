using System.Windows;
using NexPOS.Application.System;
using NexPOS.Desktop.Shell;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop;

public partial class LoginWindow : Window
{
    private readonly AuthenticationService _authenticationService;
    private readonly CurrentUserSession _currentUser;
    private readonly Action _onAuthenticated;
    private readonly string? _dataDirectory;
    private bool _isSubmitting;

    public LoginWindow(
        AuthenticationService authenticationService,
        CurrentUserSession currentUser,
        Action onAuthenticated,
        string? dataDirectory = null)
    {
        InitializeComponent();
        _authenticationService = authenticationService;
        _currentUser = currentUser;
        _onAuthenticated = onAuthenticated;
        _dataDirectory = dataDirectory;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var accounts = await _authenticationService.ListLoginAccountsAsync();
            var usernames = accounts.Select(x => x.Username).ToList();
            UsernameBox.ItemsSource = usernames;

            var saved = SavedLoginCredentialStore.Load(_dataDirectory);
            if (saved is not null)
            {
                UsernameBox.Text = saved.Value.Username;
                PasswordBox.Password = saved.Value.Password;
                RememberPasswordCheckBox.IsChecked = true;
                LoginButton.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(UsernameBox.Text))
            {
                var defaultAccount = usernames.FirstOrDefault(x => string.Equals(x, "admin", StringComparison.OrdinalIgnoreCase))
                    ?? usernames.FirstOrDefault()
                    ?? "admin";
                UsernameBox.Text = defaultAccount;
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
            var username = UsernameBox.Text.Trim();
            var password = PasswordBox.Password;
            var user = await _authenticationService.LoginAsync(username, password);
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

                // 强制改密后不再保留旧初始密码
                SavedLoginCredentialStore.Clear(_dataDirectory);
            }
            else if (RememberPasswordCheckBox.IsChecked == true)
            {
                SavedLoginCredentialStore.Save(_dataDirectory, username, password);
            }
            else
            {
                SavedLoginCredentialStore.Clear(_dataDirectory);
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
