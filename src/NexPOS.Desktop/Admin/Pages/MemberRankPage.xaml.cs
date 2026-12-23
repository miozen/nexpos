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
/// R3.3 会员排行工作区页（消费金额 / 账户余额 / 消费次数 Top50，复用 MemberManagementService）。
/// </summary>
public partial class MemberRankPage : UserControl, IAdminPage
{
    private readonly MemberManagementService _memberService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<MemberRankView> _allRanks = [];
    private int _currentPage = 1;
    private int _pageSize = 50;
    private bool _suppressFilters;

    public MemberRankPage(
        MemberManagementService memberService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _memberService = memberService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFiltered(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFiltered(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            RankGrid,
            item =>
            {
                if (CanView && item is MemberRankRow row)
                {
                    OpenProfile(row.Id);
                }
            },
            item =>
            {
                if (!CanView || item is not MemberRankRow row) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("查看画像详情", () => OpenProfile(row.Id)));
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberRank;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new MemberRankPageState(
            KeywordBox.Text.Trim(),
            RankKindCombo.SelectedIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<MemberRankPageState>(PageKey);
        if (saved is null) return;
        _suppressFilters = true;
        KeywordBox.Text = saved.Keyword;
        RankKindCombo.SelectedIndex = Math.Clamp(saved.RankKindIndex, 0, 2);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
        _suppressFilters = false;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.MemberView);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
    }

    private string CurrentRankKind =>
        (RankKindCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "consumeAmount";

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载会员排行...");
        try
        {
            var kind = CurrentRankKind;
            AmountColumn.Header = kind == "balance" ? "当前余额" : "累计消费金额";
            using (_session.BeginAdminScope())
            {
                _allRanks = await _memberService.GetRanksAsync(kind);
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            RankGrid.ItemsSource = Array.Empty<MemberRankRow>();
            GridStateOverlay.ShowError("无法加载会员排行", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            RankGrid.ItemsSource = Array.Empty<MemberRankRow>();
            GridStateOverlay.ShowError("加载会员排行失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var ranked = _allRanks
            .Select((item, idx) => new MemberRankRow(idx + 1, item.Id, item.Name, item.Phone, item.Amount, item.Times))
            .Where(x => string.IsNullOrWhiteSpace(kw)
                || x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || x.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var total = ranked.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var pageRows = ranked.Skip((_currentPage - 1) * _pageSize).Take(_pageSize).ToList();
        RankGrid.ItemsSource = pageRows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (pageRows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无排行数据", "当前条件下未查询到符合条件的会员。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private void OnRankKindChanged(object sender, SelectionChangedEventArgs e)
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
        if (sender is Button btn && btn.DataContext is MemberRankRow row)
        {
            OpenProfile(row.Id);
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

    private sealed record MemberRankRow(int Rank, long Id, string Name, string Phone, decimal Amount, int Times);
}
