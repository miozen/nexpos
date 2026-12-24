using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PermissionCatalogPage : UserControl, IAdminPage
{
    private readonly RoleManagementService _roleService;
    private readonly CurrentUserSession _session;
    private List<PermissionRow> _allRows = [];

    public PermissionCatalogPage(RoleManagementService roleService, CurrentUserSession session)
    {
        InitializeComponent();
        _roleService = roleService;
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
        try
        {
            var roleGrants = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            using (_session.BeginAdminScope())
            {
                var roles = await _roleService.ListRolesAsync();
                foreach (var role in roles.Where(r => r.Enabled))
                {
                    var perms = await _roleService.GetRolePermissionsAsync(role.Id);
                    foreach (var p in perms.Where(x => x.IsGranted))
                    {
                        if (!roleGrants.TryGetValue(p.PermissionCode, out var list))
                        {
                            list = [];
                            roleGrants[p.PermissionCode] = list;
                        }
                        list.Add(role.RoleName);
                    }
                }
            }

            _allRows = PermissionCatalog.AllCodes.Select(code => new PermissionRow(
                ResolveModule(code),
                code,
                PermissionCatalog.GetDisplayName(code),
                roleGrants.TryGetValue(code, out var names) && names.Count > 0 ? string.Join("、", names) : "（未授权）"))
                .ToList();

            ApplyFilter();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载权限目录失败：{ex.Message}");
        }
    }

    private void ApplyFilter()
    {
        var kw = SearchBox.Text.Trim();
        var filtered = string.IsNullOrWhiteSpace(kw)
            ? _allRows
            : _allRows.Where(x =>
                x.ModuleName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.PermissionCode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.DisplayName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.GrantedRolesText.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();

        PermissionsGrid.ItemsSource = filtered;
        SummaryText.Text = $"共 {filtered.Count} / {_allRows.Count} 项白名单权限";
    }

    private static string ResolveModule(string code)
    {
        if (code.StartsWith("system.user", StringComparison.Ordinal) || code.StartsWith("system.role", StringComparison.Ordinal))
            return "账号与角色";
        if (code.StartsWith("system.store", StringComparison.Ordinal) || code.StartsWith("system.backup", StringComparison.Ordinal))
            return "门店与灾备";
        if (code.StartsWith("goods.", StringComparison.Ordinal))
            return "商品与库存";
        if (code.StartsWith("member.", StringComparison.Ordinal))
            return "会员与营销";
        return "收银与订单";
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => ApplyFilter();
    private void OnSearchKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyFilter(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed record PermissionRow(string ModuleName, string PermissionCode, string DisplayName, string GrantedRolesText);
}
