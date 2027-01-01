using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Goods;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin;

/// <summary>
/// 品牌编辑弹窗内嵌调用的会员等级管理轻弹窗（D-033：与 R3.9 字典管理共享 member_level 表）。
/// </summary>
public partial class MemberLevelManageWindow : Window
{
    private readonly GoodsManagementService _goodsService;
    private readonly CurrentUserSession _session;

    public MemberLevelManageWindow(GoodsManagementService goodsService, CurrentUserSession session)
    {
        InitializeComponent();
        _goodsService = goodsService;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public IReadOnlyList<MemberLevelView> LatestLevels { get; private set; } = [];

    private async Task LoadAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                LatestLevels = (await _goodsService.ListMemberLevelsAsync()).ToList();
            }

            LevelsGrid.ItemsSource = LatestLevels.Select(x => new LevelRow(x)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var editor = new MemberLevelEditorWindow(null) { Owner = this };
        if (editor.ShowDialog() != true) return;
        await RunAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), "品牌会员等级已新增。");
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not LevelRow row) return;
        var editor = new MemberLevelEditorWindow(row.Level) { Owner = this };
        if (editor.ShowDialog() != true) return;
        await RunAsync(() => _goodsService.UpsertMemberLevelAsync(editor.Request), $"品牌会员等级「{editor.Request.DisplayName}」已更新。");
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not LevelRow row) return;
        if (!Controls.NebulaConfirmDialog.Confirm(this, "删除确认",
                $"确认删除品牌会员等级「{row.Level.DisplayName}」吗？已被品牌开放或商品引用时将拒绝删除。",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await RunAsync(() => _goodsService.RemoveMemberLevelAsync(row.Level.Id), $"品牌会员等级「{row.Level.DisplayName}」已删除。");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await LoadAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private async Task RunAsync(Func<Task> action, string successMsg)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await action();
            }

            await LoadAsync();
            FeedbackBar.Show(FeedbackLevel.Success, successMsg, autoHide: true);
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

    private sealed class LevelRow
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

        public LevelRow(MemberLevelView level)
        {
            Level = level;
            StatusText = level.Enabled ? "启用" : "停用";
            StatusBackground = level.Enabled ? EnabledBg : DisabledBg;
            StatusForeground = level.Enabled ? EnabledFg : DisabledFg;
        }

        public MemberLevelView Level { get; }
        public string DisplayName => Level.DisplayName;
        public string LevelCode => Level.LevelCode;
        public int SortOrder => Level.SortOrder;
        public string StatusText { get; }
        public Brush StatusBackground { get; }
        public Brush StatusForeground { get; }
    }
}
