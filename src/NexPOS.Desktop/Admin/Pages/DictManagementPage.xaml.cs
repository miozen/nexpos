using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// 1:1 复刻旧版系统字典管理（sys_dict + sys_dict_detail 双栏全量 CRUD，memberType 与品牌等级双向联动）。
/// </summary>
public partial class DictManagementPage : UserControl, IAdminPage
{
    private readonly SystemDictService _dictService;
    private readonly CurrentUserSession _session;
    private DictRow? _selectedDict;

    public DictManagementPage(SystemDictService dictService, CurrentUserSession session)
    {
        InitializeComponent();
        _dictService = dictService;
        _session = session;
        DictSearchBox.SearchSubmitted += () => _ = LoadDictsAsync();
        DictSearchBox.Cleared += () => _ = LoadDictsAsync();
        DetailSearchBox.SearchSubmitted += () => _ = LoadDetailsAsync();
        DetailSearchBox.Cleared += () => _ = LoadDetailsAsync();
        Loaded += async (_, _) => await LoadDictsAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysDict;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadDictsAsync(string? selectDictName = null)
    {
        var kw = DictSearchBox.Text.Trim();
        try
        {
            List<SysDictView> dicts;
            using (_session.BeginAdminScope())
            {
                dicts = await _dictService.ListDictsAsync(kw);
            }

            var rows = dicts.Select(x => new DictRow(x)).ToList();
            DictGroupList.ItemsSource = rows;

            var targetName = selectDictName ?? _selectedDict?.DictName;
            var match = !string.IsNullOrEmpty(targetName)
                ? rows.FirstOrDefault(x => string.Equals(x.DictName, targetName, StringComparison.OrdinalIgnoreCase))
                : null;
            DictGroupList.SelectedItem = match ?? rows.FirstOrDefault();
            if (DictGroupList.SelectedItem is null)
            {
                _selectedDict = null;
                DetailTitleText.Text = "字典详情";
                DetailCodeBadge.Visibility = Visibility.Collapsed;
                DictItemsGrid.ItemsSource = null;
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载系统字典失败：{ex.Message}");
        }
    }

    private async Task LoadDetailsAsync()
    {
        if (_selectedDict is null)
        {
            DictItemsGrid.ItemsSource = null;
            return;
        }

        DetailTitleText.Text = _selectedDict.DisplayTitle;
        DetailCodeText.Text = _selectedDict.DictName;
        DetailCodeBadge.Visibility = Visibility.Visible;
        var kw = DetailSearchBox.Text.Trim();
        try
        {
            List<SysDictDetailView> details;
            using (_session.BeginAdminScope())
            {
                details = await _dictService.ListDetailsAsync(_selectedDict.DictName, kw);
            }

            DictItemsGrid.ItemsSource = details.Select(x => new DetailRow(x)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载字典详情失败：{ex.Message}");
        }
    }

    private async void OnAddDictClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SysDictEditorWindow(null) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        await RunAsync(() => _dictService.UpsertDictAsync(dlg.Request), $"已新增字典「{dlg.Request.DictName}」。", dlg.Request.DictName);
    }

    private async void OnEditDictRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DictRow row }) await EditDictAsync(row.View);
    }

    private async void OnDictDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DictGroupList.SelectedItem is DictRow row) await EditDictAsync(row.View);
    }

    private async void OnContextEditDictClick(object sender, RoutedEventArgs e)
    {
        if (DictGroupList.SelectedItem is DictRow row) await EditDictAsync(row.View);
    }

    private async Task EditDictAsync(SysDictView dict)
    {
        var dlg = new SysDictEditorWindow(dict) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        await RunAsync(() => _dictService.UpsertDictAsync(dlg.Request), $"字典「{dlg.Request.DictName}」已更新。", dlg.Request.DictName);
    }

    private async void OnDeleteDictRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DictRow row }) await DeleteDictAsync(row.View);
    }

    private async void OnContextDeleteDictClick(object sender, RoutedEventArgs e)
    {
        if (DictGroupList.SelectedItem is DictRow row) await DeleteDictAsync(row.View);
    }

    private async Task DeleteDictAsync(SysDictView dict)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除系统字典",
                $"确定删除字典「{dict.DictName}」及其下属全部 {dict.DetailCount} 条字典项吗？",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await RunAsync(() => _dictService.DeleteDictAsync(dict.Id), $"已删除字典「{dict.DictName}」。");
    }

    private async void OnAddDetailClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDict is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先在左侧选中一个字典分类。");
            return;
        }

        var dlg = new SysDictDetailEditorWindow(_selectedDict.DictName, null) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        await RunAsync(() => _dictService.UpsertDetailAsync(dlg.Request), $"已新增字典项「{dlg.Request.CnDesc}」。", _selectedDict.DictName);
    }

    private async void OnEditDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DetailRow row }) await EditDetailAsync(row.View);
    }

    private async void OnDetailDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DictItemsGrid.SelectedItem is DetailRow row) await EditDetailAsync(row.View);
    }

    private async void OnContextEditDetailClick(object sender, RoutedEventArgs e)
    {
        if (DictItemsGrid.SelectedItem is DetailRow row) await EditDetailAsync(row.View);
    }

    private async Task EditDetailAsync(SysDictDetailView item)
    {
        var dlg = new SysDictDetailEditorWindow(item.Dict, item) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        await RunAsync(() => _dictService.UpsertDetailAsync(dlg.Request), $"字典项「{dlg.Request.CnDesc}」已更新。", item.Dict);
    }

    private async void OnToggleDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DetailRow row }) return;
        var v = row.View;
        var nextHidden = !v.Hidden;
        var req = new UpsertSysDictDetailRequest(v.Id, v.Dict, v.Value, v.CnDesc, v.EnDesc, v.Sort, nextHidden);
        await RunAsync(() => _dictService.UpsertDetailAsync(req),
            nextHidden ? $"已隐藏字典项「{v.CnDesc}」。" : $"已启用字典项「{v.CnDesc}」。", v.Dict);
    }

    private async void OnDeleteDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DetailRow row }) await DeleteDetailAsync(row.View);
    }

    private async void OnContextDeleteDetailClick(object sender, RoutedEventArgs e)
    {
        if (DictItemsGrid.SelectedItem is DetailRow row) await DeleteDetailAsync(row.View);
    }

    private async Task DeleteDetailAsync(SysDictDetailView item)
    {
        if (!NebulaConfirmDialog.Confirm(Window.GetWindow(this), "删除字典项",
                $"确定删除字典项「{item.CnDesc}（{item.Value}）」吗？",
                confirmText: "确认删除", isDanger: true))
        {
            return;
        }

        await RunAsync(() => _dictService.DeleteDetailAsync(item.Id), $"已删除字典项「{item.CnDesc}」。", item.Dict);
    }

    private async Task RunAsync(Func<Task> action, string successMsg, string? keepDict = null)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await action();
            }

            FeedbackBar.Show(FeedbackLevel.Success, successMsg);
            await LoadDictsAsync(keepDict);
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"操作失败：{ex.Message}");
        }
    }

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DictGroupList.SelectedItem is DictRow row)
        {
            _selectedDict = row;
            DetailSearchBox.Text = string.Empty;
            _ = LoadDetailsAsync();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadDictsAsync(_selectedDict?.DictName);

    private static Brush FreezeBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly Brush ActiveBg = FreezeBrush("#ECFDF5");
    private static readonly Brush ActiveFg = FreezeBrush("#059669");
    private static readonly Brush HiddenBg = FreezeBrush("#F1F5F9");
    private static readonly Brush HiddenFg = FreezeBrush("#64748B");

    private sealed class DictRow(SysDictView v)
    {
        public SysDictView View => v;
        public string DictName => v.DictName;
        public string DisplayTitle => string.IsNullOrWhiteSpace(v.DictDesc) ? v.DictName : v.DictDesc.Trim();
        public string CodeText => $"编码：{v.DictName}";
        public string CountText => $"{v.DetailCount} 项";
    }

    private sealed class DetailRow(SysDictDetailView v)
    {
        public SysDictDetailView View => v;
        public string Value => v.Value;
        public string CnDesc => string.IsNullOrWhiteSpace(v.CnDesc) ? v.Value : v.CnDesc;
        public int Sort => v.Sort;
        public string StatusText => v.Hidden ? "已隐藏" : "正常";
        public Brush StatusBg => v.Hidden ? HiddenBg : ActiveBg;
        public Brush StatusFg => v.Hidden ? HiddenFg : ActiveFg;
        public string ToggleText => v.Hidden ? "显示" : "隐藏";
    }
}
