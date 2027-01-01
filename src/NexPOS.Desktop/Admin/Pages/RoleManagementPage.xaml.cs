using System.ComponentModel;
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
/// R3.1 后台角色与权限管理工作区页（复用 RoleManagementService，支持权限未保存离开确认 UI-015）。
/// </summary>
public partial class RoleManagementPage : UserControl, IAdminPage
{
    private readonly RoleManagementService _roleService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<RoleListItem> _allRoles = [];
    private List<PermissionEditRow> _currentPermissions = [];
    private HashSet<string> _originalGranted = new(StringComparer.Ordinal);
    private RoleGridRow? _activeRoleRow;
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressSelectionChanged;
    private bool _suppressDirtyTrack;
    private bool _isPermissionsDirty;

    public RoleManagementPage(
        RoleManagementService roleService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _roleService = roleService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { if (ConfirmDiscardPermissionChanges()) { _currentPage = 1; BindFilteredPage(); } };
        KeywordBox.Cleared += () => { if (ConfirmDiscardPermissionChanges()) { _currentPage = 1; BindFilteredPage(); } };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadRolesAsync();

        DataGridRowInteractions.Attach(
            RolesGrid,
            item =>
            {
                if (CanEdit && item is RoleGridRow row)
                {
                    _ = EditRoleAsync(row.Role);
                }
            },
            item =>
            {
                if (!CanEdit || item is not RoleGridRow row) return null;
                var toggleLabel = row.Role.Enabled ? "停用" : "启用";
                var canModifyStatus = !string.Equals(row.Role.RoleCode, "ADMIN", StringComparison.OrdinalIgnoreCase);
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("编辑", () => _ = EditRoleAsync(row.Role)),
                    DataGridRowInteractions.CreateItem(toggleLabel, () => _ = ToggleRoleAsync(row.Role), isEnabled: canModifyStatus),
                    DataGridRowInteractions.CreateSeparator(),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteRoleAsync(row.Role), isDanger: true, isEnabled: canModifyStatus));
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadRolesAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysRoles;
    public bool HasUnsavedChanges => _isPermissionsDirty;
    public string UnsavedChangesMessage => "当前角色的权限分配存在未保存修改，确定离开吗？";

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new RoleManagementPageState(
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
        var saved = _stateStore.Get<RoleManagementPageState>(PageKey);
        if (saved is null)
        {
            return;
        }

        KeywordBox.Text = saved.Keyword;
        StatusCombo.SelectedIndex = Math.Clamp(saved.StatusFilterIndex, 0, 2);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.RoleView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.RoleEdit);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
        AddRoleButton.IsEnabled = CanEdit;
    }

    private async Task LoadRolesAsync(long? reselectRoleId = null)
    {
        GridStateOverlay.ShowLoading("正在加载角色列表...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _allRoles = await _roleService.ListRolesAsync();
            }

            BindFilteredPage(reselectRoleId);
        }
        catch (BusinessException ex)
        {
            RolesGrid.ItemsSource = Array.Empty<RoleGridRow>();
            GridStateOverlay.ShowError("无法加载角色列表", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            RolesGrid.ItemsSource = Array.Empty<RoleGridRow>();
            GridStateOverlay.ShowError("加载角色列表失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFilteredPage(long? reselectRoleId = null)
    {
        var kw = KeywordBox.Text.Trim();
        var statusIndex = StatusCombo.SelectedIndex;

        IEnumerable<RoleListItem> query = _allRoles;
        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.RoleCode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.RoleName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(x.Description) && x.Description.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        }

        if (statusIndex == 1) query = query.Where(x => x.Enabled);
        else if (statusIndex == 2) query = query.Where(x => !x.Enabled);

        var filtered = query.ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new RoleGridRow(x))
            .ToList();

        _suppressSelectionChanged = true;
        RolesGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            _suppressSelectionChanged = false;
            ClearPermissionPanel();
            GridStateOverlay.ShowEmpty("暂无符合条件的角色", "可重置筛选条件或点击“新增”创建角色。");
            return;
        }

        GridStateOverlay.Hide();
        var target = reselectRoleId.HasValue
            ? rows.FirstOrDefault(x => x.Role.Id == reselectRoleId.Value) ?? rows[0]
            : rows[0];
        RolesGrid.SelectedItem = target;
        _suppressSelectionChanged = false;
        _ = LoadRolePermissionsAsync(target);
    }

    private async void OnRoleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged)
        {
            return;
        }

        if (RolesGrid.SelectedItem is not RoleGridRow nextRow)
        {
            ClearPermissionPanel();
            return;
        }

        if (_activeRoleRow is not null && _activeRoleRow.Role.Id == nextRow.Role.Id)
        {
            return;
        }

        if (!ConfirmDiscardPermissionChanges())
        {
            _suppressSelectionChanged = true;
            RolesGrid.SelectedItem = _activeRoleRow;
            _suppressSelectionChanged = false;
            return;
        }

        await LoadRolePermissionsAsync(nextRow);
    }

    private async Task LoadRolePermissionsAsync(RoleGridRow row)
    {
        _activeRoleRow = row;
        try
        {
            List<RolePermissionView> perms;
            using (_session.BeginAdminScope())
            {
                perms = await _roleService.GetRolePermissionsAsync(row.Role.Id);
            }

            _suppressDirtyTrack = true;
            _currentPermissions = perms.Select(x => new PermissionEditRow(x)).ToList();
            _originalGranted = perms.Where(x => x.IsGranted).Select(x => x.PermissionCode).ToHashSet(StringComparer.Ordinal);
            PermissionsGrid.ItemsSource = _currentPermissions;
            SetDirtyState(false);

            var editable = !row.Role.IsBuiltin && CanEdit;
            PermissionsGrid.IsEnabled = editable;
            SelectAllPermButton.IsEnabled = editable;
            ClearAllPermButton.IsEnabled = editable;
            SavePermissionsButton.IsEnabled = editable;
            PermissionTitle.Text = row.Role.IsBuiltin
                ? $"{row.Role.RoleName}（内置管理员，始终拥有全部权限）"
                : $"{row.Role.RoleName}（{row.Role.RoleCode}）— 权限分配";
            _suppressDirtyTrack = false;
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权限失败：{ex.Message}");
        }
    }

    private void ClearPermissionPanel()
    {
        _activeRoleRow = null;
        _currentPermissions = [];
        _originalGranted.Clear();
        PermissionsGrid.ItemsSource = Array.Empty<PermissionEditRow>();
        PermissionTitle.Text = "选择左侧角色以查看或分配权限";
        SelectAllPermButton.IsEnabled = false;
        ClearAllPermButton.IsEnabled = false;
        SavePermissionsButton.IsEnabled = false;
        SetDirtyState(false);
    }

    private void OnPermissionCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressDirtyTrack)
        {
            return;
        }

        RecomputeDirtyState();
    }

    private void OnSelectAllPermissionsClick(object sender, RoutedEventArgs e)
    {
        _suppressDirtyTrack = true;
        foreach (var item in _currentPermissions)
        {
            item.IsGranted = true;
        }
        _suppressDirtyTrack = false;
        RecomputeDirtyState();
    }

    private void OnClearAllPermissionsClick(object sender, RoutedEventArgs e)
    {
        _suppressDirtyTrack = true;
        foreach (var item in _currentPermissions)
        {
            item.IsGranted = false;
        }
        _suppressDirtyTrack = false;
        RecomputeDirtyState();
    }

    private void RecomputeDirtyState()
    {
        var current = _currentPermissions.Where(x => x.IsGranted).Select(x => x.PermissionCode).ToHashSet(StringComparer.Ordinal);
        SetDirtyState(!current.SetEquals(_originalGranted));
    }

    private void SetDirtyState(bool dirty)
    {
        _isPermissionsDirty = dirty;
        UnsavedBadgeText.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool ConfirmDiscardPermissionChanges()
    {
        if (!_isPermissionsDirty)
        {
            return true;
        }

        if (NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "未保存修改确认",
                UnsavedChangesMessage,
                confirmText: "确认放弃",
                isDanger: true))
        {
            SetDirtyState(false);
            return true;
        }

        return false;
    }

    private async void OnSavePermissionsClick(object sender, RoutedEventArgs e)
    {
        if (_activeRoleRow is null)
        {
            return;
        }

        var codes = _currentPermissions.Where(x => x.IsGranted).Select(x => x.PermissionCode).ToList();
        try
        {
            using (_session.BeginAdminScope())
            {
                await _roleService.SetRolePermissionsAsync(_activeRoleRow.Role.Id, codes);
            }

            SetDirtyState(false);
            await LoadRolesAsync(reselectRoleId: _activeRoleRow.Role.Id);
            FeedbackBar.Show(FeedbackLevel.Success, $"角色「{_activeRoleRow.Role.RoleName}」权限已保存（共 {codes.Count} 项），重新登录后生效。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存权限失败：{ex.Message}");
        }
    }

    private void OnPageChanged(int page, int pageSize)
    {
        if (!ConfirmDiscardPermissionChanges())
        {
            Pager.Update(_currentPage, _pageSize, Pager.TotalCount);
            return;
        }

        _currentPage = page;
        _pageSize = pageSize;
        BindFilteredPage();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardPermissionChanges()) return;
        _currentPage = 1;
        BindFilteredPage();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardPermissionChanges()) return;
        KeywordBox.Text = string.Empty;
        StatusCombo.SelectedIndex = 0;
        _currentPage = 1;
        BindFilteredPage();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardPermissionChanges()) return;
        _ = LoadRolesAsync(_activeRoleRow?.Role.Id);
    }

    private async void OnAddRoleClick(object sender, RoutedEventArgs e)
    {
        var editor = new RoleEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;

        try
        {
            long newRoleId;
            using (_session.BeginAdminScope())
            {
                newRoleId = await _roleService.CreateRoleAsync(editor.RoleCode, editor.RoleName, editor.Description);
            }

            await LoadRolesAsync(reselectRoleId: newRoleId);
            FeedbackBar.Show(FeedbackLevel.Success, $"角色「{editor.RoleName}」已新增，请在右侧分配权限。", autoHide: true);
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

    private async void OnEditRoleClick(object sender, RoutedEventArgs e)
    {
        if (RolesGrid.SelectedItem is not RoleGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要修改的角色。", autoHide: true);
            return;
        }

        await EditRoleAsync(row.Role);
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is RoleGridRow row)
        {
            await EditRoleAsync(row.Role);
        }
    }

    private async Task EditRoleAsync(RoleListItem role)
    {
        var editor = new RoleEditorWindow(role) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true) return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _roleService.UpdateRoleAsync(role.Id, editor.RoleName, editor.Description);
            }

            await LoadRolesAsync(reselectRoleId: role.Id);
            FeedbackBar.Show(FeedbackLevel.Success, $"角色「{editor.RoleName}」信息已更新。", autoHide: true);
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

    private async void OnToggleRoleClick(object sender, RoutedEventArgs e)
    {
        if (RolesGrid.SelectedItem is not RoleGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要启停的角色。", autoHide: true);
            return;
        }

        await ToggleRoleAsync(row.Role);
    }

    private async void OnToggleRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is RoleGridRow row)
        {
            await ToggleRoleAsync(row.Role);
        }
    }

    private async Task ToggleRoleAsync(RoleListItem role)
    {
        var actionLabel = role.Enabled ? "停用" : "启用";
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "状态变更确认",
                $"确认{actionLabel}角色「{role.RoleName}」吗？",
                confirmText: $"确认{actionLabel}", isDanger: role.Enabled))
        {
            return;
        }

        try
        {
            using (_session.BeginAdminScope())
            {
                await _roleService.SetRoleEnabledAsync(role.Id, !role.Enabled);
            }

            await LoadRolesAsync(reselectRoleId: role.Id);
            FeedbackBar.Show(FeedbackLevel.Success, $"角色「{role.RoleName}」已{actionLabel}。", autoHide: true);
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

    private async void OnDeleteRoleClick(object sender, RoutedEventArgs e)
    {
        if (RolesGrid.SelectedItem is not RoleGridRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先选择要删除的角色。", autoHide: true);
            return;
        }

        await DeleteRoleAsync(row.Role);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is RoleGridRow row)
        {
            await DeleteRoleAsync(row.Role);
        }
    }

    private async Task DeleteRoleAsync(RoleListItem role)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除确认",
                $"确认删除角色「{role.RoleName}（{role.RoleCode}）」吗？",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        try
        {
            using (_session.BeginAdminScope())
            {
                await _roleService.DeleteRoleAsync(role.Id);
            }

            SetDirtyState(false);
            await LoadRolesAsync();
            FeedbackBar.Show(FeedbackLevel.Success, $"角色「{role.RoleName}」已删除。", autoHide: true);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除失败：{ex.Message}");
        }
    }

    private sealed class RoleGridRow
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

        public RoleGridRow(RoleListItem role)
        {
            Role = role;
            RoleCode = role.RoleCode;
            RoleName = role.RoleName;
            Description = string.IsNullOrWhiteSpace(role.Description) ? string.Empty : role.Description;
            StatusText = role.Enabled ? "启用" : "停用";
            StatusBackground = role.Enabled ? EnabledBg : DisabledBg;
            StatusForeground = role.Enabled ? EnabledFg : DisabledFg;
            ToggleActionText = role.Enabled ? "停用" : "启用";
            PermissionCount = role.PermissionCount;
        }

        public RoleListItem Role { get; }
        public string RoleCode { get; }
        public string RoleName { get; }
        public string Description { get; }
        public string StatusText { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
        public string ToggleActionText { get; }
        public int PermissionCount { get; }
    }

    private sealed class PermissionEditRow : INotifyPropertyChanged
    {
        private bool _isGranted;

        public PermissionEditRow(RolePermissionView view)
        {
            PermissionCode = view.PermissionCode;
            DisplayName = view.DisplayName;
            _isGranted = view.IsGranted;
        }

        public string PermissionCode { get; }
        public string DisplayName { get; }

        public bool IsGranted
        {
            get => _isGranted;
            set
            {
                if (_isGranted != value)
                {
                    _isGranted = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGranted)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
