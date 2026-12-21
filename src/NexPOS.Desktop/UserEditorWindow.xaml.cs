using System.Windows;
using NexPOS.Application.System;

namespace NexPOS.Desktop;

public sealed class RoleSelection
{
    public long Id { get; init; }
    public string RoleCode { get; init; } = string.Empty;
    public string RoleName { get; init; } = string.Empty;
    public bool IsSelected { get; set; }
    public bool IsEnabled { get; init; } = true;
}

public partial class UserEditorWindow : Window
{
    private readonly bool _isEdit;

    public UserEditorWindow(
        IReadOnlyList<RoleListItem> roles,
        UserDetail? existing,
        bool allowAdminRole)
    {
        InitializeComponent();
        _isEdit = existing is not null;

        TitleText.Text = _isEdit ? "编辑员工账号" : "新增员工账号";
        PasswordPanel.Visibility = _isEdit ? Visibility.Collapsed : Visibility.Visible;

        if (existing is not null)
        {
            UsernameBox.Text = existing.Username;
            DisplayNameBox.Text = existing.DisplayName;
            if (existing.IsBuiltin)
            {
                UsernameBox.IsReadOnly = true;
            }
        }

        var selections = roles.Select(role => new RoleSelection
        {
            Id = role.Id,
            RoleCode = role.RoleCode,
            RoleName = role.RoleName,
            IsSelected = existing?.RoleIds.Contains(role.Id) == true,
            IsEnabled = allowAdminRole || !role.IsAdmin
        }).ToList();
        RoleItems.ItemsSource = selections;
    }

    public string Username => UsernameBox.Text.Trim().ToLowerInvariant();
    public string DisplayName => DisplayNameBox.Text.Trim();
    public string Password => PasswordBox.Password;
    public IReadOnlyList<long> RoleIds => RoleItems.ItemsSource is IEnumerable<RoleSelection> selections
        ? selections.Where(x => x.IsSelected).Select(x => x.Id).ToList()
        : [];

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(DisplayName))
        {
            ErrorText.Text = "请填写登录账号和员工姓名。";
            return;
        }

        if (!_isEdit && string.IsNullOrWhiteSpace(Password))
        {
            ErrorText.Text = "请填写初始密码。";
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
