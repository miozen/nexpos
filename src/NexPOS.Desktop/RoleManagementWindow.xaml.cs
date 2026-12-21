using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop;

public partial class RoleManagementWindow : Window
{
    private readonly RoleManagementService _roleService;
    private readonly CurrentUserSession _currentUser;

    public RoleManagementWindow(RoleManagementService roleService, CurrentUserSession currentUser)
    {
        InitializeComponent();
        _roleService = roleService;
        _currentUser = currentUser;
        Loaded += async (_, _) => await LoadRolesAsync();
    }

    private RoleListItem? SelectedRole => RolesGrid.SelectedItem as RoleListItem;

    private async Task LoadRolesAsync()
    {
        StatusText.Text = string.Empty;
        var canEdit = _currentUser.HasPermission(PermissionCatalog.RoleEdit);
        AddRoleButton.IsEnabled = canEdit;
        EditRoleButton.IsEnabled = canEdit;
        ToggleRoleButton.IsEnabled = canEdit;
        DeleteRoleButton.IsEnabled = canEdit;

        try
        {
            var roles = await _roleService.ListRolesAsync();
            RolesGrid.ItemsSource = roles;
            PermissionsGrid.ItemsSource = Array.Empty<PermissionRow>();
            PermissionTitle.Text = "选择角色后查看权限";
            SavePermissionsButton.IsEnabled = false;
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

    private async void OnRoleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var role = SelectedRole;
        if (role is null)
        {
            PermissionsGrid.ItemsSource = Array.Empty<PermissionRow>();
            PermissionTitle.Text = "选择角色后查看权限";
            SavePermissionsButton.IsEnabled = false;
            return;
        }

        try
        {
            var permissions = await _roleService.GetRolePermissionsAsync(role.Id);
            PermissionsGrid.ItemsSource = permissions.Select(x => new PermissionRow(x)).ToList();
            PermissionsGrid.IsEnabled = !role.IsBuiltin && _currentUser.HasPermission(PermissionCatalog.RoleEdit);
            PermissionTitle.Text = role.IsBuiltin
                ? $"{role.RoleName}（内置角色，始终拥有全部权限）"
                : $"{role.RoleName} — 权限分配";
            SavePermissionsButton.IsEnabled = !role.IsBuiltin && _currentUser.HasPermission(PermissionCatalog.RoleEdit);
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载权限失败：{ex.Message}";
        }
    }

    private async void OnAddRoleClick(object sender, RoutedEventArgs e)
    {
        var editor = new RoleEditorWindow(null) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await _roleService.CreateRoleAsync(editor.RoleCode, editor.RoleName, editor.Description);
            await LoadRolesAsync();
            StatusText.Text = "角色已新增，请继续分配权限。";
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

    private async void OnEditRoleClick(object sender, RoutedEventArgs e)
    {
        var role = SelectedRole;
        if (role is null)
        {
            StatusText.Text = "请先选择角色。";
            return;
        }

        var editor = new RoleEditorWindow(role) { Owner = this };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await _roleService.UpdateRoleAsync(role.Id, editor.RoleName, editor.Description);
            await LoadRolesAsync();
            StatusText.Text = "角色信息已更新。";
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

    private async void OnToggleRoleClick(object sender, RoutedEventArgs e)
    {
        var role = SelectedRole;
        if (role is null)
        {
            StatusText.Text = "请先选择角色。";
            return;
        }

        try
        {
            await _roleService.SetRoleEnabledAsync(role.Id, !role.Enabled);
            await LoadRolesAsync();
            StatusText.Text = role.Enabled ? "角色已停用。" : "角色已启用。";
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

    private async void OnDeleteRoleClick(object sender, RoutedEventArgs e)
    {
        var role = SelectedRole;
        if (role is null)
        {
            StatusText.Text = "请先选择角色。";
            return;
        }

        var confirm = MessageBox.Show(
            $"确认删除角色「{role.RoleName}」？",
            "删除角色",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _roleService.DeleteRoleAsync(role.Id);
            await LoadRolesAsync();
            StatusText.Text = "角色已删除。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"删除失败：{ex.Message}";
        }
    }

    private async void OnSavePermissionsClick(object sender, RoutedEventArgs e)
    {
        var role = SelectedRole;
        if (role is null || role.IsBuiltin)
        {
            StatusText.Text = "内置管理员角色权限不可修改。";
            return;
        }

        try
        {
            var codes = PermissionsGrid.ItemsSource is IEnumerable<PermissionRow> rows
                ? rows.Where(x => x.IsGranted).Select(x => x.PermissionCode).ToList()
                : [];
            await _roleService.SetRolePermissionsAsync(role.Id, codes);
            await LoadRolesAsync();
            StatusText.Text = "权限已保存，对应用户重新登录后生效。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存权限失败：{ex.Message}";
        }
    }

    private sealed class PermissionRow : INotifyPropertyChanged
    {
        private bool _isGranted;

        public PermissionRow(RolePermissionView source)
        {
            PermissionCode = source.PermissionCode;
            DisplayName = source.DisplayName;
            _isGranted = source.IsGranted;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string PermissionCode { get; }
        public string DisplayName { get; }

        public bool IsGranted
        {
            get => _isGranted;
            set
            {
                if (_isGranted == value)
                {
                    return;
                }

                _isGranted = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGranted)));
            }
        }
    }
}
