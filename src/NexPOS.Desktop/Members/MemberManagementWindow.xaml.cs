using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Members;

public partial class MemberManagementWindow : Window
{
    private static readonly string[] RankHeaders = { "消费金额", "余额", "消费次数" };
    private static readonly string[] RankKinds = { "consumeAmount", "balance", "consumeTimes" };

    private readonly MemberManagementService _service;
    private readonly CurrentUserSession _currentUser;
    private readonly DispatcherTimer _quickSearchDebounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _suppressQuickSelection;
    private bool _suppressQuickTextChanged;
    private bool _keyboardNavigating;
    private MemberCatalogView _catalog = new(new List<MemberBrandOptionView>(), new List<MemberLevelOptionView>());

    public MemberManagementWindow(MemberManagementService service, CurrentUserSession currentUser)
    {
        InitializeComponent();
        _service = service;
        _currentUser = currentUser;
        RankKindCombo.ItemsSource = RankHeaders;
        _quickSearchDebounce.Tick += async (_, _) =>
        {
            _quickSearchDebounce.Stop();
            await OnQuickLocateAsync();
        };
        Closed += (_, _) => _quickSearchDebounce.Stop();
        Loaded += async (_, _) => await LoadAsync();
    }

    private bool CanView => _currentUser.Current is not null && _currentUser.HasPermission(PermissionCatalog.MemberView);
    private bool CanAdd => _currentUser.Current is not null && _currentUser.HasPermission(PermissionCatalog.MemberAdd);
    private bool CanEdit => _currentUser.Current is not null && _currentUser.HasPermission(PermissionCatalog.MemberEdit);
    private bool CanDelete => _currentUser.Current is not null && _currentUser.HasPermission(PermissionCatalog.MemberDelete);

    private async Task LoadAsync()
    {
        try
        {
            await LoadCoreAsync();
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private async Task LoadCoreAsync()
    {
        ApplyPermissions();
        _catalog = await _service.GetCatalogAsync();
        await LoadMembersAsync();
        await LoadMemberOptionsAsync();

        if (string.IsNullOrWhiteSpace(MergeRequestNoBox.Text))
        {
            MergeRequestNoBox.Text = GenerateRequestNo();
        }
    }

    private void ApplyPermissions()
    {
        QuickLocateButton.IsEnabled = SearchButton.IsEnabled = CanView;
        TemplateButton.IsEnabled = ExportButton.IsEnabled = CanView;
        LogQueryButton.IsEnabled = DormantQueryButton.IsEnabled = RankQueryButton.IsEnabled = CanView;
        AddButton.IsEnabled = ImportButton.IsEnabled = CanAdd;
        EditButton.IsEnabled = MergePreviewButton.IsEnabled = MergeExecuteButton.IsEnabled = CanEdit;
        DeleteButton.IsEnabled = CanDelete;
    }

    private async Task LoadMembersAsync(MemberQuery? query = null)
    {
        var result = await _service.ListMembersAsync(query ?? new MemberQuery(null, null, null, null, Size: 200));
        MembersGrid.ItemsSource = result.Items.Select(MemberRow.From).ToList();
    }

    private async Task LoadMemberOptionsAsync()
    {
        var result = await _service.ListMembersAsync(new MemberQuery(null, null, null, null, Size: 200));
        var options = result.Items.Select(MemberOptionRow.From).ToList();
        MergeSourceCombo.ItemsSource = options;
        MergeTargetCombo.ItemsSource = options;
    }

    private async Task RunAsync(Func<Task> action, string successMessage)
    {
        try
        {
            await action();
            await LoadCoreAsync();
            StatusText.Text = successMessage;
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"操作失败：{ex.Message}";
        }
    }

    // ---------- 查询 ----------

    // 旧版 el-select 的 remote-method：输入即搜，Element Plus 默认 300ms 防抖。
    private void OnQuickSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressQuickTextChanged)
        {
            return;
        }

        _quickSearchDebounce.Stop();
        _quickSearchDebounce.Start();
    }

    private async void OnQuickSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when QuickCandidatesList.Items.Count > 0:
                MoveQuickSelection(1);
                e.Handled = true;
                break;
            case Key.Up when QuickCandidatesList.Items.Count > 0:
                MoveQuickSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                _quickSearchDebounce.Stop();
                if (!QuickCandidatePopup.IsOpen || QuickCandidatesList.Items.Count == 0)
                {
                    await OnQuickLocateAsync();
                }

                if (QuickCandidatePopup.IsOpen && QuickCandidatesList.Items.Count > 0)
                {
                    // 旧版 default-first-option：未手动高亮时回车直接选第一条。
                    var index = QuickCandidatesList.SelectedIndex >= 0
                        ? QuickCandidatesList.SelectedIndex
                        : 0;
                    await LocateCandidateAsync((MemberOptionRow)QuickCandidatesList.Items[index]!);
                }
                break;
            case Key.Escape when QuickCandidatePopup.IsOpen:
                ClearQuickCandidates();
                e.Handled = true;
                break;
        }
    }

    private void MoveQuickSelection(int delta)
    {
        var count = QuickCandidatesList.Items.Count;
        _keyboardNavigating = true;
        QuickCandidatesList.SelectedIndex = MemberQuickSearchPolicy.MoveIndex(QuickCandidatesList.SelectedIndex, delta, count);
        if (QuickCandidatesList.SelectedItem is not null)
        {
            QuickCandidatesList.ScrollIntoView(QuickCandidatesList.SelectedItem);
        }
        _keyboardNavigating = false;
    }

    private void OnQuickCandidatesKeyDown(object sender, KeyEventArgs e) => OnQuickSearchKeyDown(sender, e);

    private async void OnQuickLocateClick(object sender, RoutedEventArgs e) => await OnQuickLocateAsync();

    private async Task OnQuickLocateAsync()
    {
        var term = QuickSearchBox.Text.Trim();
        if (term.Length == 0)
        {
            // 旧版 el-select clear：清空输入后恢复全部会员。
            ClearQuickCandidates();
            CodeFilterBox.Text = string.Empty;
            await LoadAsync();
            StatusText.Text = "已显示全部会员。";
            return;
        }

        if (!MemberQuickSearchPolicy.ShouldSearch(term))
        {
            ClearQuickCandidates();
            StatusText.Text = "纯数字请输入至少 4 位。";
            return;
        }

        try
        {
            // 旧版 pos-search 返回全部候选，输入即自动展开，绝不自动取第一条定位。
            var matches = await _service.SearchMembersAsync(term);
            if (matches.Count == 0)
            {
                ClearQuickCandidates();
                StatusText.Text = "未找到匹配的会员。";
                return;
            }

            _suppressQuickSelection = true;
            QuickCandidatesList.ItemsSource = matches.Select(MemberOptionRow.From).ToList();
            QuickCandidatesList.SelectedIndex = -1;
            _suppressQuickSelection = false;
            QuickCandidatePopup.IsOpen = true;
            StatusText.Text = $"找到 {matches.Count} 位匹配会员，可用上下键选择或回车定位。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnQuickCandidateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressQuickSelection || _keyboardNavigating ||
            QuickCandidatesList.SelectedItem is not MemberOptionRow option)
        {
            return;
        }

        // 鼠标点选即定位；清空选中以支持重复点选同一候选。
        await LocateCandidateAsync(option);
    }

    private async Task LocateCandidateAsync(MemberOptionRow option)
    {
        _suppressQuickSelection = true;
        QuickCandidatesList.SelectedItem = null;
        _suppressQuickSelection = false;
        ClearQuickCandidates();
        CodeFilterBox.Text = option.Code;
        NameFilterBox.Text = string.Empty;
        PhoneFilterBox.Text = string.Empty;
        TypeFilterBox.Text = string.Empty;
        try
        {
            await LoadMembersAsync(new MemberQuery(option.Code, null, null, null, Size: 200));
            StatusText.Text = $"已定位会员：{option.Name}（{option.Code} / {option.Phone}）。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void ClearQuickCandidates()
    {
        _quickSearchDebounce.Stop();
        _suppressQuickSelection = true;
        QuickCandidatesList.ItemsSource = null;
        QuickCandidatesList.SelectedIndex = -1;
        QuickCandidatePopup.IsOpen = false;
        _suppressQuickSelection = false;
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        ClearQuickCandidates();
        var query = new MemberQuery(
            CodeFilterBox.Text.Trim(),
            NameFilterBox.Text.Trim(),
            PhoneFilterBox.Text.Trim(),
            TypeFilterBox.Text.Trim(),
            Size: 200);
        await RunAsync(() => LoadMembersAsync(query), "查询完成。");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        CodeFilterBox.Text = string.Empty;
        NameFilterBox.Text = string.Empty;
        PhoneFilterBox.Text = string.Empty;
        TypeFilterBox.Text = string.Empty;
        _suppressQuickTextChanged = true;
        QuickSearchBox.Text = string.Empty;
        _suppressQuickTextChanged = false;
        ClearQuickCandidates();
        await LoadAsync();
        StatusText.Text = "会员档案已刷新。";
    }

    // ---------- 档案维护 ----------

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var editor = new MemberEditorWindow(null, _catalog) { Owner = this };
        if (editor.ShowDialog() != true || editor.Request is null)
        {
            return;
        }

        var request = editor.Request;
        await RunAsync(() => _service.UpsertAsync(request), "会员已新增。");
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        var row = SelectedMemberRow();
        if (row is null)
        {
            StatusText.Text = "请先选择会员。";
            return;
        }

        var detail = await _service.GetDetailAsync(row.Id);
        if (detail is null)
        {
            StatusText.Text = "会员不存在或已被删除。";
            return;
        }

        var editor = new MemberEditorWindow(detail, _catalog) { Owner = this };
        if (editor.ShowDialog() != true || editor.Request is null)
        {
            return;
        }

        var request = editor.Request;
        await RunAsync(() => _service.UpsertAsync(request), "会员已更新。");
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var row = SelectedMemberRow();
        if (row is null)
        {
            StatusText.Text = "请先选择会员。";
            return;
        }

        await DeleteMemberAsync(row);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not MemberRow row)
        {
            return;
        }
        await DeleteMemberAsync(row);
    }

    private async Task DeleteMemberAsync(MemberRow row)
    {
        if (System.Windows.MessageBox.Show(MemberUiText.DeleteConfirm, "删除确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await RunAsync(() => _service.DeleteAsync(new[] { row.Id }), "会员已逻辑删除。");
    }

    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not MemberRow row)
        {
            return;
        }

        new MemberProfileWindow(_service, row.Id) { Owner = this }.ShowDialog();
    }

    private void OnBusinessPendingClick(object sender, RoutedEventArgs e) => StatusText.Text = MemberUiText.BusinessPending;

    private void OnBenefitsPendingClick(object sender, RoutedEventArgs e) => StatusText.Text = MemberUiText.BenefitsPending;

    // ---------- 导入导出 ----------

    private async void OnTemplateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = await _service.BuildTemplateAsync();
            var dialog = new SaveFileDialog
            {
                FileName = view.FileName,
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                AddExtension = true
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var levels = _catalog.Levels.Where(x => x.Enabled).Select(x => x.DisplayName).ToList();
            MemberXlsx.Write(dialog.FileName, view, levels);
            StatusText.Text = $"模板已下载：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"模板下载失败：{ex.Message}";
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var rows = MemberXlsx.ReadImportRows(dialog.FileName, _catalog);
            var message = await _service.ImportMembersAsync(rows);
            await LoadCoreAsync();
            StatusText.Text = message;
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"导入失败：{ex.Message}";
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = await _service.ExportAssetsAsync();
            var dialog = new SaveFileDialog
            {
                FileName = view.FileName,
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                AddExtension = true
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            MemberXlsx.Write(dialog.FileName, view);
            StatusText.Text = $"资产大表已导出：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"导出失败：{ex.Message}";
        }
    }

    // ---------- 流水、沉睡与排行 ----------

    private async void OnLogQueryClick(object sender, RoutedEventArgs e)
    {
        var query = new MemberLogQuery(
            null,
            LogPhoneBox.Text.Trim(),
            LogTypeBox.Text.Trim(),
            LogOperateBox.Text.Trim(),
            Size: 200);
        try
        {
            var result = await _service.QueryLogsAsync(query);
            LogsGrid.ItemsSource = result.Items.Select(MemberLogRow.From).ToList();
            StatusText.Text = $"查询到会员流水 {result.Total} 条。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnDormantQueryClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(DormantDaysBox.Text.Trim(), out var days) || days <= 0)
        {
            StatusText.Text = "天数参数异常";
            return;
        }

        try
        {
            var members = await _service.GetDormantAsync(days);
            DormantGrid.ItemsSource = members.Select(MemberRow.From).ToList();
            StatusText.Text = $"查询到 {members.Count} 位沉睡会员。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnRankQueryClick(object sender, RoutedEventArgs e)
    {
        var kind = RankKinds[Math.Clamp(RankKindCombo.SelectedIndex, 0, RankKinds.Length - 1)];
        try
        {
            var ranks = await _service.GetRanksAsync(kind);
            RankGrid.ItemsSource = ranks.Select(MemberRankRow.From).ToList();
            StatusText.Text = $"已按“{RankHeaders[Math.Clamp(RankKindCombo.SelectedIndex, 0, RankHeaders.Length - 1)]}”生成 Top50 排行。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    // ---------- 合并 ----------

    private async void OnMergeSelectedClick(object sender, RoutedEventArgs e)
    {
        var row = SelectedMemberRow();
        if (row is null)
        {
            StatusText.Text = "请先选择要合并的来源会员。";
            return;
        }

        await LoadMemberOptionsAsync();
        MemberTabs.SelectedIndex = 3;
        MergeSourceCombo.SelectedItem = ((IEnumerable<MemberOptionRow>)MergeSourceCombo.ItemsSource)
            .FirstOrDefault(x => x.Id == row.Id);
        if (ReferenceEquals(MergeSourceCombo.SelectedItem, MergeTargetCombo.SelectedItem))
        {
            MergeTargetCombo.SelectedItem = null;
        }
        StatusText.Text = "已带入来源会员，请选择目标会员并预览影响。";
    }

    private async void OnMergePreviewClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetMergeIds(out var sourceId, out var targetId))
        {
            return;
        }

        try
        {
            var preview = await _service.MergePreviewAsync(sourceId, targetId);
            MergePreviewText.Text =
                $"来源：{preview.Source.Name}（{preview.Source.Phone}，余额 {preview.Source.Balance:N2}，券 {preview.Source.Coupon:N2}）\n" +
                $"目标：{preview.Target.Name}（{preview.Target.Phone}，余额 {preview.Target.Balance:N2}，券 {preview.Target.Coupon:N2}）\n" +
                $"来源订单 {preview.SourceOrderCount} 笔，未用满减券 {preview.SourceUnusedCouponCount} 张。";
            MergeBlockersText.Text = preview.Blockers.Count == 0
                ? string.Empty
                : string.Join("\n", preview.Blockers);
            StatusText.Text = preview.MergeAllowed ? "可以合并。" : "存在阻断项，暂不能合并。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnMergeExecuteClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetMergeIds(out var sourceId, out var targetId))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(MergeReasonBox.Text))
        {
            StatusText.Text = "请填写合并原因。";
            return;
        }

        if (System.Windows.MessageBox.Show(MemberUiText.MergeConfirm, "合并确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var requestNo = string.IsNullOrWhiteSpace(MergeRequestNoBox.Text)
            ? GenerateRequestNo()
            : MergeRequestNoBox.Text.Trim();
        var command = new MemberMergeCommand(requestNo, sourceId, targetId, MergeReasonBox.Text.Trim());

        await RunAsync(() => _service.MergeAsync(command), "会员合并已完成。");
        MergeRequestNoBox.Text = GenerateRequestNo();
        MergePreviewText.Text = "合并已完成；请选择新的会员继续预览。";
        MergeBlockersText.Text = string.Empty;
    }

    private bool TryGetMergeIds(out long sourceId, out long targetId)
    {
        sourceId = (MergeSourceCombo.SelectedItem as MemberOptionRow)?.Id ?? 0;
        targetId = (MergeTargetCombo.SelectedItem as MemberOptionRow)?.Id ?? 0;
        if (sourceId == 0 || targetId == 0 || sourceId == targetId)
        {
            StatusText.Text = "请选择两个不同的有效会员。";
            return false;
        }
        return true;
    }

    private static string GenerateRequestNo()
        => $"MERGE-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}";

    private MemberRow? SelectedMemberRow() => MembersGrid.SelectedItem as MemberRow;
}
