using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.0 会员档案样板页面（R2-005 / UI-012 / UI-013 / UI-015 / UI-020）：
/// 复用已有 MemberManagementService 与原生模态编辑窗，演示统一后台工作区规范。
/// </summary>
public partial class MemberProfileSamplePage : UserControl, IAdminPage
{
    private readonly MemberManagementService _memberService;
    private readonly MemberAssetBenefitService? _assetService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private MemberCatalogView _catalog = new([], []);
    private int _currentPage = 1;
    private int _pageSize = 50;
    private string _orderBy = "updateTime";
    private string _orderDirection = "desc";
    private bool _suppressNoteDirty;
    private bool _isNoteDirty;
    private MemberRow? _activeNoteRow;

    public MemberProfileSamplePage(
        MemberManagementService memberService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore,
        MemberAssetBenefitService? assetService = null)
    {
        InitializeComponent();
        _memberService = memberService;
        _assetService = assetService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { if (ConfirmDiscardUnsavedNote()) { _currentPage = 1; _ = LoadPageAsync(); } };
        KeywordBox.Cleared += () => { if (ConfirmDiscardUnsavedNote()) { _currentPage = 1; _ = LoadPageAsync(); } };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadPageAsync();

        DataGridRowInteractions.Attach(
            MembersGrid,
            item =>
            {
                if (CanEdit && item is MemberRow row)
                {
                    _ = EditMemberAsync(row.Id);
                }
            },
            item =>
            {
                if (item is not MemberRow row) return null;
                var items = new List<object>();
                if (CanView)
                {
                    items.Add(DataGridRowInteractions.CreateItem("详情", () => OpenMemberProfile(row.Id)));
                }

                if (CanEdit)
                {
                    if (_assetService is not null)
                    {
                        items.Add(DataGridRowInteractions.CreateItem("充值 / 扣减", () => OpenRecharge(row)));
                    }
                    items.Add(DataGridRowInteractions.CreateItem("编辑", () => _ = EditMemberAsync(row.Id)));
                    items.Add(DataGridRowInteractions.CreateItem("合并", () => _ = MergeMemberAsync(row.Id)));
                }

                if (CanDelete)
                {
                    if (items.Count > 0) items.Add(DataGridRowInteractions.CreateSeparator());
                    items.Add(DataGridRowInteractions.CreateItem("删除", () => _ = DeleteMemberAsync(row), isDanger: true));
                }

                return items.Count > 0 ? DataGridRowInteractions.CreateMenu(items.ToArray()) : null;
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadInitialAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberProfile;
    public bool HasUnsavedChanges => _isNoteDirty;
    public string UnsavedChangesMessage => "会员备注草稿存在未保存修改，确定离开当前页面吗？";

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new MemberProfilePageState(
            KeywordBox.Text.Trim(),
            _currentPage,
            _pageSize,
            _orderBy,
            _orderDirection));
    }

    public void DisposePage()
    {
        Pager.PageChanged -= OnPageChanged;
    }

    private void OnRechargeRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MemberRow row })
        {
            OpenRecharge(row);
        }
    }

    private void OpenRecharge(MemberRow row)
    {
        if (_assetService is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "会员资产服务未注入，无法办理充值。");
            return;
        }

        if (!ConfirmDiscardUnsavedNote())
        {
            return;
        }

        var win = new MemberRechargeWindow(_assetService, _session, row.Id, row.Name, row.Phone, row.Balance, row.Coupon, row.VoucherCount)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true && win.Result is not null)
        {
            FeedbackBar.Show(FeedbackLevel.Success, $"办理成功（单号 {win.Result.OrderNo}），余额 ¥{win.Result.AfterBalance:0.00} / 券 ¥{win.Result.AfterCoupon:0.00} / 满减券 {win.Result.AfterUnusedVoucherCount} 张。");
            _ = LoadPageAsync();
        }
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<MemberProfilePageState>(PageKey);
        if (saved is null)
        {
            return;
        }

        KeywordBox.Text = saved.Keyword;
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _orderBy = saved.OrderBy;
        _orderDirection = saved.OrderDirection;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.MemberView);
    private bool CanAdd => _session.HasAdminPermission(PermissionCatalog.MemberAdd);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.MemberEdit);
    private bool CanDelete => _session.HasAdminPermission(PermissionCatalog.MemberDelete);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
        TemplateButton.IsEnabled = ExportButton.IsEnabled = CanView;
        AddButton.IsEnabled = ImportButton.IsEnabled = CanAdd;
    }

    private async Task LoadInitialAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                _catalog = await _memberService.GetCatalogAsync();
            }
        }
        catch
        {
            // Catalog failure will be surfaced by LoadPageAsync if permission/db fails.
        }

        await LoadPageAsync();
    }

    private async Task LoadPageAsync()
    {
        GridStateOverlay.ShowLoading("正在加载会员档案...", $"当前第 {_currentPage} 页 · 每页 {_pageSize} 条");
        try
        {
            MemberListResult result;
            using (_session.BeginAdminScope())
            {
                result = await _memberService.ListMembersAsync(new MemberQuery(
                    Code: null,
                    Name: null,
                    Phone: null,
                    Type: null,
                    Page: _currentPage,
                    Size: _pageSize,
                    OrderBy: _orderBy,
                    OrderDirection: _orderDirection,
                    Keyword: NullIfEmpty(KeywordBox.Text)));
            }

            var rows = result.Items.Select(MemberRow.From).ToList();
            MembersGrid.ItemsSource = rows;
            _currentPage = result.Page;
            _pageSize = result.Size;
            Pager.Update(result.Page, result.Size, result.Total);
            SaveState(_stateStore);
            ResetQuickNoteEditor(null);

            if (rows.Count == 0)
            {
                GridStateOverlay.ShowEmpty("暂无会员数据", "可调整筛选条件后重新搜索，或点击“新增”创建会员档案。");
            }
            else
            {
                GridStateOverlay.Hide();
            }
        }
        catch (BusinessException ex)
        {
            MembersGrid.ItemsSource = Array.Empty<MemberRow>();
            GridStateOverlay.ShowError("无法加载会员档案", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            MembersGrid.ItemsSource = Array.Empty<MemberRow>();
            GridStateOverlay.ShowError("加载会员档案失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void OnPageChanged(int page, int pageSize)
    {
        if (!ConfirmDiscardUnsavedNote())
        {
            Pager.Update(_currentPage, _pageSize, Pager.TotalCount);
            return;
        }

        _currentPage = page;
        _pageSize = pageSize;
        _ = LoadPageAsync();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardUnsavedNote())
        {
            return;
        }

        _currentPage = 1;
        _ = LoadPageAsync();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardUnsavedNote())
        {
            return;
        }

        KeywordBox.Text = string.Empty;
        _currentPage = 1;
        _ = LoadPageAsync();
        FeedbackBar.Show(FeedbackLevel.Info, "已重置筛选条件。", autoHide: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardUnsavedNote())
        {
            return;
        }

        _ = LoadPageAsync();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var editor = new MemberEditorWindow(null, _catalog)
        {
            Owner = Window.GetWindow(this)
        };
        if (editor.ShowDialog() != true || editor.Request is null)
        {
            return;
        }

        await ExecuteAdminActionAsync(async () =>
        {
            await _memberService.UpsertAsync(editor.Request);
        }, "新增会员成功。");
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (MembersGrid.SelectedItem is not MemberRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先在列表中选择一条要修改的会员记录。", autoHide: true);
            return;
        }

        await EditMemberAsync(row.Id);
    }

    private async void OnMergeRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberRow row)
        {
            await MergeMemberAsync(row.Id);
        }
    }

    private async Task MergeMemberAsync(long sourceMemberId)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有合并会员的权限。", autoHide: true);
            return;
        }

        try
        {
            MemberView? source;
            MemberListResult allMembers;
            using (_session.BeginAdminScope())
            {
                source = await _memberService.GetDetailAsync(sourceMemberId);
                allMembers = await _memberService.ListMembersAsync(new MemberQuery(null, null, null, null, Page: 1, Size: 200));
            }

            if (source is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "该会员不存在或已被删除。", autoHide: true);
                return;
            }

            if (allMembers.Items.Count < 2)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "至少需要 2 位有效会员才能执行合并。", autoHide: true);
                return;
            }

            var dlg = new MemberMergeWindow(_memberService, _session, source, allMembers.Items)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() == true && dlg.Merged)
            {
                FeedbackBar.Show(FeedbackLevel.Success, $"会员「{source.Name}」合并成功。", autoHide: true);
                await LoadPageAsync();
            }
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"合并会员失败：{ex.Message}");
        }
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberRow row)
        {
            await EditMemberAsync(row.Id);
        }
    }

    private async Task EditMemberAsync(long memberId)
    {
        try
        {
            MemberView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _memberService.GetDetailAsync(memberId);
            }

            if (detail is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "未找到该会员记录，可能已被删除。");
                return;
            }

            var editor = new MemberEditorWindow(detail, _catalog)
            {
                Owner = Window.GetWindow(this)
            };
            if (editor.ShowDialog() != true || editor.Request is null)
            {
                return;
            }

            await ExecuteAdminActionAsync(async () =>
            {
                await _memberService.UpsertAsync(editor.Request);
            }, "修改会员成功。");
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"编辑会员失败：{ex.Message}");
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (MembersGrid.SelectedItem is not MemberRow row)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先在列表中选择一条要删除的会员记录。", autoHide: true);
            return;
        }

        await DeleteMemberAsync(row);
    }

    private async void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberRow row)
        {
            await DeleteMemberAsync(row);
        }
    }

    private async Task DeleteMemberAsync(MemberRow row)
    {
        if (!NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "删除确认",
                $"确认删除会员「{row.Name}」（{row.Phone}）吗？\n删除前系统会自动执行余额、券额及关联记录守卫校验。",
                confirmText: "确认删除",
                isDanger: true))
        {
            return;
        }

        await ExecuteAdminActionAsync(async () =>
        {
            await _memberService.DeleteAsync([row.Id]);
        }, $"已删除会员「{row.Name}」。");
    }

    private void OnProfileRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not MemberRow row)
        {
            return;
        }

        OpenMemberProfile(row.Id);
    }

    private void OpenMemberProfile(long memberId)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                new MemberProfileWindow(_memberService, memberId)
                {
                    Owner = Window.GetWindow(this)
                }.ShowDialog();
            }
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"编辑会员失败：{ex.Message}");
        }
    }

    private async void OnTemplateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var view = await _memberService.BuildTemplateAsync();
                var dialog = new SaveFileDialog
                {
                    Title = "保存会员导入模板",
                    Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                    FileName = view.FileName,
                    AddExtension = true
                };
                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                var levels = _catalog.Levels.Where(x => x.Enabled).Select(x => x.DisplayName).ToList();
                MemberXlsx.Write(dialog.FileName, view, levels);
                FeedbackBar.Show(FeedbackLevel.Success, $"已导出导入模板：{dialog.FileName}", autoHide: true);
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"模板导出失败：{ex.Message}");
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择老会员导入 Excel",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var rows = MemberXlsx.ReadImportRows(dialog.FileName, _catalog);
            string message;
            using (_session.BeginAdminScope())
            {
                message = await _memberService.ImportMembersAsync(rows);
            }

            await LoadPageAsync();
            FeedbackBar.Show(FeedbackLevel.Success, message, autoHide: true);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导入失败：{ex.Message}");
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var view = await _memberService.ExportAssetsAsync();
                var dialog = new SaveFileDialog
                {
                    Title = "导出会员资产报表",
                    Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                    FileName = view.FileName,
                    AddExtension = true
                };
                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                MemberXlsx.Write(dialog.FileName, view);
                FeedbackBar.Show(FeedbackLevel.Success, $"已导出会员资产报表：{dialog.FileName}", autoHide: true);
            }
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MembersGrid.SelectedItem is MemberRow row)
        {
            ResetQuickNoteEditor(row);
        }
        else
        {
            ResetQuickNoteEditor(null);
        }
    }

    private void ResetQuickNoteEditor(MemberRow? row)
    {
        _activeNoteRow = row;
        _suppressNoteDirty = true;
        _isNoteDirty = false;
        UnsavedBadgeText.Visibility = Visibility.Collapsed;
        SaveNoteButton.IsEnabled = false;

        if (row is null)
        {
            QuickNoteLabel.Text = "选中会员备注草稿：";
            QuickNoteBox.Text = string.Empty;
            QuickNoteBox.IsEnabled = false;
        }
        else
        {
            QuickNoteLabel.Text = $"备注草稿（{row.Name}）：";
            QuickNoteBox.Text = row.Remark ?? string.Empty;
            QuickNoteBox.IsEnabled = CanEdit;
        }

        _suppressNoteDirty = false;
    }

    private void OnQuickNoteChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressNoteDirty || _activeNoteRow is null)
        {
            return;
        }

        var changed = !string.Equals(QuickNoteBox.Text, _activeNoteRow.Remark ?? string.Empty, StringComparison.Ordinal);
        _isNoteDirty = changed;
        UnsavedBadgeText.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        SaveNoteButton.IsEnabled = changed && CanEdit;
    }

    private async void OnSaveNoteClick(object sender, RoutedEventArgs e)
    {
        if (_activeNoteRow is null || !_isNoteDirty)
        {
            return;
        }

        var targetId = _activeNoteRow.Id;
        var newRemark = QuickNoteBox.Text;

        await ExecuteAdminActionAsync(async () =>
        {
            var detail = await _memberService.GetDetailAsync(targetId)
                ?? throw new BusinessException(BizErrorCode.ValidationFailed, "会员不存在。");
            var req = new MemberUpsertRequest(
                detail.Id,
                detail.Name,
                detail.Type,
                detail.Phone,
                detail.Province,
                detail.City,
                detail.District,
                detail.Address,
                detail.Coupon,
                newRemark,
                new Dictionary<string, string>(detail.BrandLevels));
            await _memberService.UpsertAsync(req);
        }, "会员备注已保存。");
    }

    private bool ConfirmDiscardUnsavedNote()
    {
        if (!_isNoteDirty)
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
            _isNoteDirty = false;
            UnsavedBadgeText.Visibility = Visibility.Collapsed;
            return true;
        }

        return false;
    }

    private async Task ExecuteAdminActionAsync(Func<Task> action, string successMessage)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await action();
            }

            _isNoteDirty = false;
            UnsavedBadgeText.Visibility = Visibility.Collapsed;
            await LoadPageAsync();
            FeedbackBar.Show(FeedbackLevel.Success, successMessage, autoHide: true);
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

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
