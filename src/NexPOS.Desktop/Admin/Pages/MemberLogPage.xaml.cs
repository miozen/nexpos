using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.3 会员资金与资产流水工作区页（复用 MemberManagementService.QueryLogsAsync）。
/// </summary>
public partial class MemberLogPage : UserControl, IAdminPage
{
    private readonly MemberManagementService _memberService;
    private readonly MemberAssetBenefitService? _assetService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<MemberLogView> _loadedLogs = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public MemberLogPage(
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
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFiltered(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFiltered(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            LogsGrid,
            item =>
            {
                if (!CanView || item is not MemberLogGridRow row) return;
                if (_assetService is not null && !string.IsNullOrWhiteSpace(row.OrderNo) && row.OrderNo.StartsWith("RC", StringComparison.OrdinalIgnoreCase))
                {
                    OpenRechargeAudit(row.OrderNo);
                }
                else if (row.MemberId > 0)
                {
                    OpenProfile(row.MemberId);
                }
            },
            item =>
            {
                if (!CanView || item is not MemberLogGridRow row) return null;
                var items = new List<MenuItem>();
                if (_assetService is not null && !string.IsNullOrWhiteSpace(row.OrderNo) && row.OrderNo.StartsWith("RC", StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(DataGridRowInteractions.CreateItem("充值单据审计 / 红冲", () => OpenRechargeAudit(row.OrderNo)));
                }
                if (row.MemberId > 0)
                {
                    items.Add(DataGridRowInteractions.CreateItem("查看会员画像", () => OpenProfile(row.MemberId)));
                }
                return items.Count > 0 ? DataGridRowInteractions.CreateMenu(items.ToArray()) : null;
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberLog;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new MemberLogPageState(
            KeywordBox.Text.Trim(),
            TypeCombo.SelectedIndex,
            OperateCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void OpenRechargeAudit(string orderNo)
    {
        if (_assetService is null) return;
        var win = new RechargeOrderDetailWindow(_assetService, _session, orderNo)
        {
            Owner = Window.GetWindow(this)
        };
        win.ShowDialog();
        if (win.WasVoided)
        {
            FeedbackBar.Show(FeedbackLevel.Success, $"充值单【{orderNo}】已完成红冲。");
            _ = LoadAsync();
        }
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<MemberLogPageState>(PageKey);
        if (saved is null) return;
        _suppressFilters = true;
        KeywordBox.Text = saved.Keyword;
        TypeCombo.SelectedIndex = Math.Clamp(saved.TypeIndex, 0, 3);
        OperateCombo.SelectedIndex = Math.Clamp(saved.OperateIndex, 0, 5);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _suppressFilters = false;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.MemberView);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
    }

    private string? SelectedTypeTag =>
        NullIfEmpty((TypeCombo.SelectedItem as ComboBoxItem)?.Tag as string);

    private string? SelectedOperateTag =>
        NullIfEmpty((OperateCombo.SelectedItem as ComboBoxItem)?.Tag as string);

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载会员资金流水...");
        try
        {
            using (_session.BeginAdminScope())
            {
                var result = await _memberService.QueryLogsAsync(
                    new MemberLogQuery(null, null, SelectedTypeTag, SelectedOperateTag, Page: 1, Size: 200));
                _loadedLogs = result.Items;
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            LogsGrid.ItemsSource = Array.Empty<MemberLogGridRow>();
            GridStateOverlay.ShowError("无法加载资金流水", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            LogsGrid.ItemsSource = Array.Empty<MemberLogGridRow>();
            GridStateOverlay.ShowError("加载资金流水失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var filtered = _loadedLogs
            .Where(x => string.IsNullOrWhiteSpace(kw)
                || (!string.IsNullOrWhiteSpace(x.MemberName) && x.MemberName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(x.MemberPhone) && x.MemberPhone.Contains(kw, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(x.OrderNo) && x.OrderNo.Contains(kw, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(x.Remark) && x.Remark.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new MemberLogGridRow(x))
            .ToList();

        LogsGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无资金流水记录", "会员发生充值、消费、退款或调整后将自动记录流水。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilters || !IsLoaded) return;
        _currentPage = 1;
        _ = LoadAsync();
    }

    private void OnPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        BindFiltered();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        BindFiltered();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MemberLogGridRow row && row.MemberId > 0)
        {
            OpenProfile(row.MemberId);
        }
    }

    private void OpenProfile(long memberId)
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
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class MemberLogGridRow(MemberLogView log)
    {
        public long MemberId => log.MemberId;
        public string CreateTimeText => log.CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string MemberName => log.MemberName ?? string.Empty;
        public string MemberPhone => log.MemberPhone ?? string.Empty;
        public string TypeText => log.Type switch
        {
            "BALANCE" => "余额",
            "COUPON" => "会员券",
            "VOUCHER" => "满减券",
            _ => log.Type
        };
        public string OperateText => log.OperateType switch
        {
            "RECHARGE" => "充值",
            "CONSUME" => "消费",
            "REFUND" => "退款",
            "VOID" => "红冲",
            "ADJUST" => "调整",
            _ => log.OperateType
        };
        public decimal Amount => log.Amount;
        public decimal AfterAmount => log.AfterAmount;
        public string OrderNo => log.OrderNo ?? string.Empty;
        public string Remark => log.Remark ?? string.Empty;
    }
}
