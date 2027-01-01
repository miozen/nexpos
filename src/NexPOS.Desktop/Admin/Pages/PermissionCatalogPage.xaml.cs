using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 权限管理：默认按目录折叠，仅展示目录（DIR）与菜单（MENU）层级；支持展开/折叠、增删改查、双击编辑与右键菜单。
/// </summary>
public partial class PermissionCatalogPage : UserControl, IAdminPage
{
    private readonly SystemPermissionService _permService;
    private readonly CurrentUserSession _session;
    private readonly Action? _onNavigationChanged;
    private readonly HashSet<long> _expandedDirIds = [];
    private List<SysPermissionView> _allDirAndMenu = [];
    private bool _allExpanded;

    public PermissionCatalogPage(
        SystemPermissionService permService,
        CurrentUserSession session,
        Action? onNavigationChanged = null)
    {
        InitializeComponent();
        _permService = permService;
        _session = session;
        _onNavigationChanged = onNavigationChanged;
        SearchBox.SearchSubmitted += RenderVisibleRows;
        SearchBox.Cleared += RenderVisibleRows;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysPermissions;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        try
        {
            List<SysPermissionView> all;
            using (_session.BeginAdminScope())
            {
                all = await _permService.ListTreeFlatAsync();
            }

            // 仅展示目录与菜单项（功能按钮由权限白名单与角色管理统一管控）
            _allDirAndMenu = all.Where(x => x.PermissionType is SysPermission.TypeDir or SysPermission.TypeMenu).ToList();
            RenderVisibleRows();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权限管理失败：{ex.Message}");
        }
    }

    private void RenderVisibleRows()
    {
        var kw = SearchBox.Text.Trim();
        var isSearching = !string.IsNullOrEmpty(kw);
        var childrenCountByParent = _allDirAndMenu
            .GroupBy(x => x.ParentId)
            .ToDictionary(g => g.Key, g => g.Count());

        var rows = new List<PermRow>();
        if (isSearching)
        {
            var matched = _allDirAndMenu.Where(x =>
                x.PermissionName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.Permission ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (x.RouterPath ?? string.Empty).Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var item in matched)
            {
                var hasKids = childrenCountByParent.GetValueOrDefault(item.Id, 0) > 0;
                rows.Add(new PermRow(item, hasKids, true));
            }
        }
        else
        {
            foreach (var dir in _allDirAndMenu.Where(x => x.ParentId == 0))
            {
                var kids = _allDirAndMenu.Where(x => x.ParentId == dir.Id).ToList();
                var expanded = _expandedDirIds.Contains(dir.Id);
                rows.Add(new PermRow(dir, kids.Count > 0, expanded));
                if (expanded)
                {
                    foreach (var menu in kids)
                    {
                        rows.Add(new PermRow(menu, false, false));
                    }
                }
            }
        }

        PermissionsGrid.ItemsSource = rows;
        var dirCount = _allDirAndMenu.Count(x => x.PermissionType == SysPermission.TypeDir);
        var menuCount = _allDirAndMenu.Count(x => x.PermissionType == SysPermission.TypeMenu);
        SummaryText.Text = $"共 {dirCount} 个目录 / {menuCount} 项菜单";
    }

    private void OnToggleDirClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PermRow row }) return;
        if (!_expandedDirIds.Add(row.View.Id))
        {
            _expandedDirIds.Remove(row.View.Id);
        }
        RenderVisibleRows();
    }

    private void OnToggleAllClick(object sender, RoutedEventArgs e)
    {
        _allExpanded = !_allExpanded;
        _expandedDirIds.Clear();
        if (_allExpanded)
        {
            foreach (var d in _allDirAndMenu.Where(x => x.PermissionType == SysPermission.TypeDir))
            {
                _expandedDirIds.Add(d.Id);
            }
        }
        ToggleAllBtn.Content = _allExpanded ? "全部折叠" : "展开全部";
        RenderVisibleRows();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e) => await OpenEditorAsync(null, 0);

    private async void OnAddChildRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermRow row })
        {
            _expandedDirIds.Add(row.View.Id);
            await OpenEditorAsync(null, row.View.Id);
        }
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermRow row }) await OpenEditorAsync(row.View, null);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermRow row }) await DeleteNodeAsync(row.View);
    }

    private async void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PermissionsGrid.SelectedItem is PermRow row)
        {
            if (row.HasChildren && !row.IsExpanded)
            {
                _expandedDirIds.Add(row.View.Id);
                RenderVisibleRows();
                return;
            }
            await OpenEditorAsync(row.View, null);
        }
    }

    private async void OnContextAddChildClick(object sender, RoutedEventArgs e)
    {
        if (PermissionsGrid.SelectedItem is PermRow row && row.View.PermissionType == SysPermission.TypeDir)
        {
            _expandedDirIds.Add(row.View.Id);
            await OpenEditorAsync(null, row.View.Id);
        }
    }

    private async void OnContextEditClick(object sender, RoutedEventArgs e)
    {
        if (PermissionsGrid.SelectedItem is PermRow row) await OpenEditorAsync(row.View, null);
    }

    private async void OnContextDeleteClick(object sender, RoutedEventArgs e)
    {
        if (PermissionsGrid.SelectedItem is PermRow row) await DeleteNodeAsync(row.View);
    }

    private async Task OpenEditorAsync(SysPermissionView? existing, long? defaultParentId)
    {
        var dlg = new SysPermissionEditorWindow(existing, _allDirAndMenu, defaultParentId)
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _permService.UpsertAsync(dlg.Request);
            }

            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "已新增导航权限节点，左侧菜单已实时同步。" : "导航权限节点已更新，左侧菜单已实时同步。");
            await LoadAsync();
            _onNavigationChanged?.Invoke();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存失败：{ex.Message}");
        }
    }

    private async Task DeleteNodeAsync(SysPermissionView node)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除权限节点",
                $"确定删除「{node.PermissionName}」及其全部下级节点吗？",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        try
        {
            int removed;
            using (_session.BeginAdminScope())
            {
                removed = await _permService.DeleteCascadeAsync(node.Id);
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"已删除 {removed} 个权限节点，左侧菜单已实时同步。");
            await LoadAsync();
            _onNavigationChanged?.Invoke();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除失败：{ex.Message}");
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => RenderVisibleRows();
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) RenderVisibleRows(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class PermRow(SysPermissionView v, bool hasChildren, bool isExpanded)
    {
        public SysPermissionView View => v;
        public bool HasChildren => hasChildren;
        public bool IsExpanded => isExpanded;
        public string ExpanderGlyph => isExpanded ? "▼" : "▶";
        public Visibility ExpanderVisibility => hasChildren ? Visibility.Visible : Visibility.Collapsed;
        public string IndentedName => v.ParentId > 0 ? $"　　└ {v.PermissionName}" : v.PermissionName;
        public FontWeight NameWeight => v.PermissionType == SysPermission.TypeDir ? FontWeights.SemiBold : FontWeights.Normal;
        public string TypeDisplay => v.PermissionType == SysPermission.TypeDir ? "目录" : "菜单";
        public string Permission => v.Permission ?? string.Empty;
        public string PathDisplay => !string.IsNullOrWhiteSpace(v.ComponentPath)
            ? $"{v.RouterPath} ({v.ComponentPath})"
            : (v.RouterPath ?? string.Empty);
        public int Sort => v.Sort;
        public string HiddenText => v.Hidden ? "是" : "否";
        public Visibility CanAddChildVisibility => v.PermissionType == SysPermission.TypeDir ? Visibility.Visible : Visibility.Collapsed;
    }
}
