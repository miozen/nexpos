using System.Windows;
using System.Windows.Controls;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 未迁移或待整合模块的诚实状态页（禁止伪造成功结果）；若已有前期迁移窗口则提供真实入口。
/// </summary>
public partial class UnmigratedModulePage : UserControl, IAdminPage
{
    private readonly Action? _openExistingModuleAction;

    public UnmigratedModulePage(
        string pageKey,
        string title,
        string plannedStage,
        string description,
        string? existingActionLabel = null,
        Action? openExistingModuleAction = null)
    {
        InitializeComponent();
        PageKey = pageKey;
        TitleText.Text = title;
        StageBadgeText.Text = $"规划阶段：{plannedStage}";
        DescriptionText.Text = description;
        _openExistingModuleAction = openExistingModuleAction;

        if (!string.IsNullOrWhiteSpace(existingActionLabel) && openExistingModuleAction is not null)
        {
            OpenLegacyWindowButton.Content = existingActionLabel;
            OpenLegacyWindowButton.Visibility = Visibility.Visible;
        }
    }

    public string PageKey { get; }
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private void OnOpenLegacyClick(object sender, RoutedEventArgs e)
    {
        _openExistingModuleAction?.Invoke();
    }
}
