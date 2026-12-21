using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop;

public partial class UserManagementWindow : Window
{
    private readonly UserManagementService _userService;
    private readonly CurrentUserSession _currentUser;

    public UserManagementWindow(UserManagementService userService, CurrentUserSession currentUser)
    {
        InitializeComponent();
        _userService = userService;
        _currentUser = currentUser;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        StatusText.Text = string.Empty;
        var canEdit = _currentUser.HasPermission(PermissionCatalog.UserEdit);
        AddButton.IsEnabled = canEdit;
        EditButton.IsEnabled = canEdit;
        ToggleButton.IsEnabled = canEdit;
        ResetButton.IsEnabled = _currentUser.HasPermission(PermissionCatalog.UserResetPassword);

        try
        {
            var users = await _userService.ListUsersAsync();
            UsersGrid.ItemsSource = users.Select(user => new UserRow(user)).ToList();
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private UserRow? Selected => UsersGrid.SelectedItem as UserRow;

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var roles = await _userService.ListAssignableRolesAsync();
            var editor = new UserEditorWindow(roles, existing: null, allowAdminRole: false) { Owner = this };
            if (editor.ShowDialog() != true)
            {
                return;
            }

            await _userService.CreateUserAsync(new CreateUserRequest(
                editor.Username,
                editor.DisplayName,
                editor.Password,
                editor.RoleIds));
            await LoadAsync();
            StatusText.Text = "员工账号已新增，首次登录需修改密码。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"新增失败：{ex.Message}";
        }
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null)
        {
            StatusText.Text = "请先选择员工账号。";
            return;
        }

        try
        {
            var detail = await _userService.GetUserAsync(selected.User.Id);
            var roles = await _userService.ListAssignableRolesAsync();
            var editor = new UserEditorWindow(roles, detail, allowAdminRole: detail.IsBuiltin) { Owner = this };
            if (editor.ShowDialog() != true)
            {
                return;
            }

            await _userService.UpdateUserAsync(new UpdateUserRequest(
                detail.Id,
                editor.Username,
                editor.DisplayName,
                editor.RoleIds));
            await LoadAsync();
            StatusText.Text = "员工账号已更新。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"编辑失败：{ex.Message}";
        }
    }

    private async void OnToggleClick(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null)
        {
            StatusText.Text = "请先选择员工账号。";
            return;
        }

        try
        {
            await _userService.SetUserEnabledAsync(selected.User.Id, !selected.User.Enabled);
            await LoadAsync();
            StatusText.Text = selected.User.Enabled ? "账号已停用。" : "账号已启用。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"操作失败：{ex.Message}";
        }
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null)
        {
            StatusText.Text = "请先选择员工账号。";
            return;
        }

        var dialog = new PasswordResetWindow(selected.User.DisplayName) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await _userService.ResetPasswordAsync(selected.User.Id, dialog.Password);
            await LoadAsync();
            StatusText.Text = "密码已重置，该账号下次登录必须修改密码。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"重置失败：{ex.Message}";
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
        => await LoadAsync();

    private sealed class UserRow
    {
        public UserRow(UserListItem user)
        {
            User = user;
            Username = user.Username;
            DisplayName = user.DisplayName;
            RoleCodesText = user.RoleCodes.Count == 0 ? "未分配角色" : string.Join("、", user.RoleCodes);
            Enabled = user.Enabled;
            MustChangePassword = user.MustChangePassword;
            LastLoginText = user.LastLoginAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "从未登录";
        }

        public UserListItem User { get; }
        public string Username { get; }
        public string DisplayName { get; }
        public string RoleCodesText { get; }
        public bool Enabled { get; }
        public bool MustChangePassword { get; }
        public string LastLoginText { get; }
    }
}
