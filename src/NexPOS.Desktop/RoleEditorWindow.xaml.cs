using System.Windows;
using NexPOS.Application.System;

namespace NexPOS.Desktop;

public partial class RoleEditorWindow : Window
{
    public RoleEditorWindow(RoleListItem? existing)
    {
        InitializeComponent();
        TitleText.Text = existing is null ? "新增角色" : "编辑角色";
        if (existing is not null)
        {
            RoleCodeBox.Text = existing.RoleCode;
            RoleCodeBox.IsReadOnly = true;
            RoleNameBox.Text = existing.RoleName;
            DescriptionBox.Text = existing.Description ?? string.Empty;
        }
    }

    public string RoleCode => RoleCodeBox.Text.Trim().ToUpperInvariant();
    public string RoleName => RoleNameBox.Text.Trim();
    public string? Description => string.IsNullOrWhiteSpace(DescriptionBox.Text) ? null : DescriptionBox.Text.Trim();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (string.IsNullOrWhiteSpace(RoleCode) || string.IsNullOrWhiteSpace(RoleName))
        {
            ErrorText.Text = "请填写角色编码和角色名称。";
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
