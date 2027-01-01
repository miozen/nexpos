using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.1 后台员工账号管理工作区页（复用 UserManagementService，严格在独立管理员作用域内执行）。
/// </summary>
public partial class UserManagementPage : UserControl, IAdminPage
{
    private readonly UserManagementService _userService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<UserListItem> _allUsers = [];
    private int _currentPage = 1;
    private int _pageSize = 50;

    public UserManagementPage(
        UserManagementService userService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _userService = userService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFilteredPage(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFilteredPage(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadUsersAsync();

        DataGridRowInteractions.Attach(
            UsersGrid,
            item =>
            {
                if (CanEdit && item is UserGridRow row)
                {
                    _ = EditUserAsync(row.User);
                }
            },
            item =>
            {
                if (item is not UserGridRow row) return null;
                var items = new List<object>();
                if (CanEdit)
                {
                    var toggleLabel = row.User.Enabled ? "停用" : "启用";
                    var canToggle = !string.Equals(row.User.Username, "admin", StringComparison.OrdinalIgnoreCase);
                    items.Add(DataGridRowInteractions.CreateItem("编辑", () => _ = EditUserAsync(row.User)));
                    items.Add(DataGridRowInteractions.CreateItem(toggleLabel, () => _ = ToggleUserAsync(row.User), isEnabled: canToggle));
                }

                if (CanResetPassword)
                {
                    if (items.Count > 0) items.Add(DataGridRowInteractions.CreateSeparator());
                    items.Add(DataGridRowInteractions.CreateItem("重置密码", () => _ = ResetPasswordAsync(row.User), isDanger: true));
                }

                return items.Count > 0 ? DataGridRowInteractions.CreateMenu(items.ToArray()) : null;
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadUsersAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysUsers;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new UserManagementPageState(
            KeywordBox.Text.Trim(),
            StatusCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage()
    {
        Pager.PageChanged -= OnPageChanged;
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<UserManagementPageState>(PageKey);
        if (saved is null)
        {
            return;
        }

        KeywordBox.Text = saved.Keyword;
        StatusCombo.SelectedIndex = Math.Clamp(saved.StatusFilterIndex, 0, 2);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.UserView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.UserEdit);
    private bool CanResetPassword => _session.HasAdminPermission(PermissionCatalog.UserResetPassword);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
        AddButton.IsEnabled = CanEdit;
    }

    private async Task LoadUsersAsync()
    {
        GridStateOverlay.ShowLoading("正在加载员工账号...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _allUsers = await _userService.ListUsersAsync();
            }

            BindFilteredPage();
        }
        catch (BusinessException ex)
        {
            UsersGrid.ItemsSource = Array.Empty<UserGridRow>();
            GridStateOverlay.ShowError("无法加载员工账号", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            UsersGrid.ItemsSource = Array.Empty<UserGridRow>();
            GridStateOverlay.ShowError("加载员工账号失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFilteredPage()
    {
        var kw = KeywordBox.Text.Trim();
        var statusIndex = StatusCombo.SelectedIndex;

        IEnumerable<UserListItem> query = _allUsers;
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.Username.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        if (statusIndex == 1)
        {
            query = query.Where(x => x.Enabled);
        }
        else if (statusIndex == 2)
        {
            query = query.Where(x => !x.Enabled);
        }

        var filtered = query.ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var pageRows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new UserGridRow(x))
            .ToList();

        UsersGrid.ItemsSource = pageRows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (pageRows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无符合条件的员工账号", "可重置筛选条件或点击“新增”创建员工账号。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindFilteredPage();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        BindFilteredPage();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        KeywordBox.Text = string.Empty;
        StatusCombo.SelectedIndex = 0;
        _currentPage = 1;
        BindFilteredPage();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadUsersAsync();

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        try
        {
            List<RoleListItem> roles;
            using (_session.BeginAdminScope())
            {
                roles = await _userService.ListAssignableRolesAsync();
            }

            var editor = new UserEditorWindow(roles, existing: null, allowAdminRole: false)
            {
                Owner = Window.GetWindow(this)
            };
            if (editor.ShowDialog() != true)
            {
                return;
            }

            using (_session.BeginAdminScope())
            {
                await _userService.CreateUserAsync(new CreateUserRequest(
                    editor.Username,
                    editor.DisplayName,
                    editor.Password,
                    editor.RoleIds));
            }

            await LoadUsersAsync();
            FeedbackBar.Show(FeedbackLevel.Success, "员工账号已新增，首次登录需修改密码。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"新增失败：{ex.Message}");
        }
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要修改的员工账号。", autoHide: true);
            return;
        }

        await EditUserAsync(row.User);
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is UserGridRow row)
        {
            await EditUserAsync(row.User);
        }
    }

    private async Task EditUserAsync(UserListItem user)
    {
        try
        {
            UserDetail detail;
            List<RoleListItem> roles;
            using (_session.BeginAdminScope())
            {
                detail = await _userService.GetUserAsync(user.Id);
                roles = await _userService.ListAssignableRolesAsync();
            }

            var editor = new UserEditorWindow(roles, detail, allowAdminRole: detail.IsBuiltin)
            {
                Owner = Window.GetWindow(this)
            };
            if (editor.ShowDialog() != true)
            {
                return;
            }

            using (_session.BeginAdminScope())
            {
                await _userService.UpdateUserAsync(new UpdateUserRequest(
                    detail.Id,
                    editor.Username,
                    editor.DisplayName,
                    editor.RoleIds));
            }

            await LoadUsersAsync();
            FeedbackBar.Show(FeedbackLevel.Success, $"员工「{editor.DisplayName}」账号信息已更新。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"编辑失败：{ex.Message}");
        }
    }

    private async void OnToggleClick(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要启停的员工账号。", autoHide: true);
            return;
        }

        await ToggleUserAsync(row.User);
    }

    private async void OnToggleRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is UserGridRow row)
        {
            await ToggleUserAsync(row.User);
        }
    }

    private async Task ToggleUserAsync(UserListItem user)
    {
        var actionLabel = user.Enabled ? "停用" : "启用";
        if (!NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "状态变更确认",
                $"确认{actionLabel}员工账号「{user.DisplayName}（{user.Username}）」吗？",
                confirmText: $"确认{actionLabel}",
                isDanger: user.Enabled))
        {
            return;
        }

        try
        {
            using (_session.BeginAdminScope())
            {
                await _userService.SetUserEnabledAsync(user.Id, !user.Enabled);
            }

            await LoadUsersAsync();
            FeedbackBar.Show(FeedbackLevel.Success, $"账号「{user.Username}」已{actionLabel}。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"操作失败：{ex.Message}");
        }
    }

    private async void OnResetPasswordClick(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要重置密码的员工账号。", autoHide: true);
            return;
        }

        await ResetPasswordAsync(row.User);
    }

    private async void OnResetRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is UserGridRow row)
        {
            await ResetPasswordAsync(row.User);
        }
    }

    private async Task ResetPasswordAsync(UserListItem user)
    {
        var dialog = new PasswordResetWindow(user.DisplayName)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            using (_session.BeginAdminScope())
            {
                await _userService.ResetPasswordAsync(user.Id, dialog.Password);
            }

            await LoadUsersAsync();
            FeedbackBar.Show(FeedbackLevel.Success, $"账号「{user.Username}」密码已重置，下次登录必须修改密码。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"重置失败：{ex.Message}");
        }
    }

    private sealed class UserGridRow
    {
        private static readonly SolidColorBrush EnabledBg = Freeze("#ECFDF5");
        private static readonly SolidColorBrush EnabledFg = Freeze("#059669");
        private static readonly SolidColorBrush DisabledBg = Freeze("#FEF2F2");
        private static readonly SolidColorBrush DisabledFg = Freeze("#DC2626");

        private static SolidColorBrush Freeze(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public UserGridRow(UserListItem user)
        {
            User = user;
            Username = user.Username;
            DisplayName = user.DisplayName;
            RoleCodesText = user.RoleCodes.Count == 0 ? "未分配角色" : string.Join("、", user.RoleCodes);
            StatusText = user.Enabled ? "启用" : "停用";
            StatusBackground = user.Enabled ? EnabledBg : DisabledBg;
            StatusForeground = user.Enabled ? EnabledFg : DisabledFg;
            ToggleActionText = user.Enabled ? "停用" : "启用";
            MustChangeText = user.MustChangePassword ? "待改密" : "正常";
            LastLoginText = user.LastLoginAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "从未登录";
        }

        public UserListItem User { get; }
        public string Username { get; }
        public string DisplayName { get; }
        public string RoleCodesText { get; }
        public string StatusText { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
        public string ToggleActionText { get; }
        public string MustChangeText { get; }
        public string LastLoginText { get; }
    }
}
