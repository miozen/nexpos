using System.Windows;
using NexPOS.Application.System;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin;

public partial class SysPermissionEditorWindow : Window
{
    private readonly long? _editingId;

    public SysPermissionEditorWindow(
        SysPermissionView? existing,
        IReadOnlyList<SysPermissionView> allNodes,
        long? defaultParentId = null)
    {
        InitializeComponent();
        _editingId = existing?.Id;

        var parents = new List<ParentOption> { new(0, "顶级目录（无上级）") };
        foreach (var n in allNodes.Where(x => x.Id != _editingId && x.PermissionType != SysPermission.TypeButton))
        {
            var indent = new string('　', n.Depth);
            parents.Add(new ParentOption(n.Id, $"{indent}{n.PermissionName}"));
        }
        ParentCombo.ItemsSource = parents;

        if (existing is not null)
        {
            Title = "编辑资源权限";
            HeadingText.Text = $"编辑资源权限：{existing.PermissionName}";
            TypeDirRadio.IsChecked = existing.PermissionType == SysPermission.TypeDir;
            TypeMenuRadio.IsChecked = existing.PermissionType == SysPermission.TypeMenu;
            TypeButtonRadio.IsChecked = existing.PermissionType == SysPermission.TypeButton;
            NameBox.Text = existing.PermissionName;
            ParentCombo.SelectedValue = existing.ParentId;
            PermCodeBox.Text = existing.Permission ?? string.Empty;
            IconBox.Text = existing.Icon ?? string.Empty;
            RouteBox.Text = existing.RouterPath ?? string.Empty;
            CompNameBox.Text = existing.ComponentName ?? string.Empty;
            CompPathBox.Text = existing.ComponentPath ?? string.Empty;
            SortBox.Text = existing.Sort.ToString();
            HiddenCheck.IsChecked = existing.Hidden;
        }
        else
        {
            ParentCombo.SelectedValue = defaultParentId ?? 0L;
            if (defaultParentId is > 0)
            {
                var parent = allNodes.FirstOrDefault(x => x.Id == defaultParentId.Value);
                if (parent?.PermissionType == SysPermission.TypeDir) TypeMenuRadio.IsChecked = true;
                else if (parent?.PermissionType == SysPermission.TypeMenu) TypeButtonRadio.IsChecked = true;
            }
        }

        UpdateFieldVisibility();
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public UpsertSysPermissionRequest Request { get; private set; } = null!;

    private string SelectedType =>
        TypeButtonRadio.IsChecked == true ? SysPermission.TypeButton :
        TypeMenuRadio.IsChecked == true ? SysPermission.TypeMenu : SysPermission.TypeDir;

    private void OnTypeChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) UpdateFieldVisibility();
    }

    private void UpdateFieldVisibility()
    {
        var type = SelectedType;
        var isButton = type == SysPermission.TypeButton;
        var isMenu = type == SysPermission.TypeMenu;
        NameLabel.Text = isButton ? "权限名称 *" : "标题 *";
        IconPanel.Visibility = isButton ? Visibility.Collapsed : Visibility.Visible;
        RoutePanel.Visibility = isButton ? Visibility.Collapsed : Visibility.Visible;
        HiddenPanel.Visibility = isButton ? Visibility.Collapsed : Visibility.Visible;
        ComponentPanel.Visibility = isMenu ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length is < 2 or > 40)
        {
            ShowError("权限名称/标题长度必须在 2 到 40 个字符之间。");
            return;
        }

        var type = SelectedType;
        if (type == SysPermission.TypeButton && string.IsNullOrWhiteSpace(PermCodeBox.Text))
        {
            ShowError("按钮类型必须填写权限标识（例如 system.user.edit）。");
            return;
        }

        if (!int.TryParse(SortBox.Text.Trim(), out var sort) || sort < 0 || sort > 999)
        {
            ShowError("排序必须为 0 到 999 之间的整数。");
            return;
        }

        var parentId = ParentCombo.SelectedValue is long pid ? pid : 0L;
        Request = new UpsertSysPermissionRequest(
            _editingId,
            name,
            type,
            parentId,
            IconBox.Text.Trim(),
            PermCodeBox.Text.Trim(),
            RouteBox.Text.Trim(),
            CompNameBox.Text.Trim(),
            CompPathBox.Text.Trim(),
            sort,
            HiddenCheck.IsChecked == true);
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }

    private sealed record ParentOption(long Id, string Display);
}
