using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Shell;

/// <summary>
/// 后台管理二次身份验证窗口（UI-003 / UI-014）。
/// </summary>
public partial class AdminAuthDialog : Window
{
    private readonly AuthenticationService _authService;
    private readonly CurrentUserSession _session;
    private bool _isSubmitting;

    public AdminAuthDialog(AuthenticationService authService, CurrentUserSession session)
    {
        InitializeComponent();
        _authService = authService;
        _session = session;

        var cashier = _session.CashierUser;
        CashierContextText.Text = cashier is null
            ? "当前收银员：未登录"
            : $"当前收银员：{cashier.DisplayName}（{cashier.Username}）— 收银会话保持不变";

        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var accounts = await _authService.ListLoginAccountsAsync();
            var usernames = accounts.Select(x => x.Username).ToList();
            UsernameBox.ItemsSource = usernames;
            if (usernames.Contains("admin", StringComparer.OrdinalIgnoreCase))
            {
                UsernameBox.Text = usernames.First(x => string.Equals(x, "admin", StringComparison.OrdinalIgnoreCase));
                PasswordBox.Focus();
            }
            else if (usernames.Count > 0)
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

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        _isSubmitting = true;
        ErrorText.Text = string.Empty;
        ConfirmButton.IsEnabled = false;
        ConfirmButton.Content = "验证中...";
        LoadingBar.Visibility = Visibility.Visible;

        try
        {
            var adminUser = await _authService.AuthenticateAdminAsync(UsernameBox.Text, PasswordBox.Password);
            if (adminUser.MustChangePassword)
            {
                using (_session.BeginAdminScope())
                {
                    var changeWindow = new ChangePasswordWindow(_authService, adminUser.Id, forced: true)
                    {
                        Owner = this
                    };
                    var changed = changeWindow.ShowDialog() == true;
                    if (!changed)
                    {
                        _authService.LogoutAdmin();
                        ErrorText.Text = "必须先修改初始密码后才能进入后台。";
                        PasswordBox.Clear();
                        PasswordBox.Focus();
                        return;
                    }
                }
            }

            DialogResult = true;
            Close();
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"身份验证失败：{ex.Message}";
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
        finally
        {
            _isSubmitting = false;
            ConfirmButton.IsEnabled = true;
            ConfirmButton.Content = "验证并进入后台";
            LoadingBar.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
