using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 1:1 复刻旧版系统资源权限管理（sys_permission：DIR 目录 / MENU 菜单 / BUTTON 按钮全量树形 CRUD）。
/// </summary>
public partial class PermissionCatalogPage : UserControl, IAdminPage
{
    private readonly SystemPermissionService _permService;
    private readonly CurrentUserSession _session;
    private List<SysPermissionView> _allNodes = [];

    public PermissionCatalogPage(SystemPermissionService permService, CurrentUserSession session)
    {
        InitializeComponent();
        _permService = permService;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysPermissions;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var kw = SearchBox.Text.Trim();
        var typeTag = TypeFilterCombo.SelectedItem is ComboBoxItem { Tag: string t } ? t : string.Empty;
        try
        {
            List<SysPermissionView> rows;
            using (_session.BeginAdminScope())
            {
                _allNodes = await _permService.ListTreeFlatAsync();
                rows = string.IsNullOrEmpty(kw) && string.IsNullOrEmpty(typeTag)
                    ? _allNodes
                    : await _permService.ListTreeFlatAsync(kw, typeTag);
            }

            PermissionsGrid.ItemsSource = rows.Select(x => new PermRow(x)).ToList();
            SummaryText.Text = $"共 {rows.Count} 项资源权限节点";
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权限管理失败：{ex.Message}");
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e) => await OpenEditorAsync(null, 0);

    private async void OnAddChildRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermRow row }) await OpenEditorAsync(null, row.View.Id);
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
        if (PermissionsGrid.SelectedItem is PermRow row) await OpenEditorAsync(row.View, null);
    }

    private async void OnContextAddChildClick(object sender, RoutedEventArgs e)
    {
        if (PermissionsGrid.SelectedItem is PermRow row && row.View.PermissionType != SysPermission.TypeButton)
            await OpenEditorAsync(null, row.View.Id);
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
        var dlg = new SysPermissionEditorWindow(existing, _allNodes, defaultParentId)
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

            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "已新增资源权限节点。" : "资源权限节点已更新。");
            await LoadAsync();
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
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除资源权限",
                $"确定删除权限节点「{node.PermissionName}」及其全部子节点吗？",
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

            FeedbackBar.Show(FeedbackLevel.Success, $"已删除 {removed} 个权限节点。");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除失败：{ex.Message}");
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) _ = LoadAsync(); }
    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class PermRow(SysPermissionView v)
    {
        public SysPermissionView View => v;
        public string IndentedName => $"{new string('　', v.Depth)}{(v.Depth > 0 ? "└ " : string.Empty)}{v.PermissionName}";
        public string TypeDisplay => v.PermissionType switch
        {
            SysPermission.TypeDir => "目录",
            SysPermission.TypeMenu => "菜单",
            SysPermission.TypeButton => "按钮",
            _ => v.PermissionType
        };
        public string Permission => v.Permission ?? string.Empty;
        public string PathDisplay => !string.IsNullOrWhiteSpace(v.ComponentPath)
            ? $"{v.RouterPath} ({v.ComponentPath})"
            : (v.RouterPath ?? string.Empty);
        public int Sort => v.Sort;
        public string HiddenText => v.Hidden ? "是" : "否";
        public Visibility CanAddChildVisibility => v.PermissionType == SysPermission.TypeButton ? Visibility.Collapsed : Visibility.Visible;
    }
}
