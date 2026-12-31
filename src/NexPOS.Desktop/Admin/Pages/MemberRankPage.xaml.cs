using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.3 会员排行工作区页（1:1 复刻旧版 rank/index.vue 三栏并排 Top 50 金榜：累计消费榜 / 当前余额榜 / 消费频次榜）。
/// </summary>
public partial class MemberRankPage : UserControl, IAdminPage
{
    private readonly MemberManagementService _memberService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<MemberRankView> _consumeRanks = [];
    private List<MemberRankView> _balanceRanks = [];
    private List<MemberRankView> _frequencyRanks = [];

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
        KeywordBox.SearchSubmitted += BindFiltered;
        KeywordBox.Cleared += BindFiltered;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        AttachBoardInteractions(ConsumeGrid);
        AttachBoardInteractions(BalanceGrid);
        AttachBoardInteractions(FrequencyGrid);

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
        store.Set(PageKey, new MemberRankPageState(KeywordBox.Text.Trim(), 0, 1, 50));
    }

    public void DisposePage()
    {
    }

    private void AttachBoardInteractions(DataGrid grid)
    {
        DataGridRowInteractions.Attach(
            grid,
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
    }

    private void RestoreState()
    {
        var saved = _stateStore.Get<MemberRankPageState>(PageKey);
        if (saved is null) return;
        KeywordBox.Text = saved.Keyword;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.MemberView);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载三榜 Top 50 数据...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _consumeRanks = await _memberService.GetRanksAsync("consumeAmount");
                _balanceRanks = await _memberService.GetRanksAsync("balance");
                _frequencyRanks = await _memberService.GetRanksAsync("consumeTimes");
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            ClearGrids();
            GridStateOverlay.ShowError("无法加载会员排行", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            ClearGrids();
            GridStateOverlay.ShowError("加载会员排行失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void ClearGrids()
    {
        ConsumeGrid.ItemsSource = Array.Empty<MemberRankRow>();
        BalanceGrid.ItemsSource = Array.Empty<MemberRankRow>();
        FrequencyGrid.ItemsSource = Array.Empty<MemberRankRow>();
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var consumeRows = MapBoard(_consumeRanks, kw, x => $"¥{x.Amount:N2}");
        var balanceRows = MapBoard(_balanceRanks, kw, x => $"¥{x.Amount:N2}");
        var freqRows = MapBoard(_frequencyRanks, kw, x => $"{x.Times} 次");

        ConsumeGrid.ItemsSource = consumeRows;
        BalanceGrid.ItemsSource = balanceRows;
        FrequencyGrid.ItemsSource = freqRows;
        SaveState(_stateStore);

        if (consumeRows.Count == 0 && balanceRows.Count == 0 && freqRows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无排行数据", "当前条件下未查询到符合条件的会员。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
    }

    private static List<MemberRankRow> MapBoard(
        IReadOnlyList<MemberRankView> source,
        string kw,
        Func<MemberRankView, string> metricFormatter)
    {
        return source
            .Select((item, idx) => new MemberRankRow(idx + 1, item.Id, item.Name, item.Phone, metricFormatter(item)))
            .Where(x => string.IsNullOrWhiteSpace(kw)
                || x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || x.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => BindFiltered();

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

    private static string MaskPhone(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone) || phone.Length != 11) return phone ?? string.Empty;
        return $"{phone[..3]}****{phone[7..]}";
    }

    private sealed class MemberRankRow(int rank, long id, string name, string phone, string metricText)
    {
        private static readonly Brush GoldBrush = Freeze(220, 38, 38);
        private static readonly Brush SilverBrush = Freeze(217, 119, 6);
        private static readonly Brush BronzeBrush = Freeze(180, 83, 9);
        private static readonly Brush NormalBrush = Freeze(148, 163, 184);

        private static Brush Freeze(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public int Rank { get; } = rank;
        public long Id { get; } = id;
        public string Name { get; } = name;
        public string Phone { get; } = phone;
        public string MaskedPhone { get; } = MaskPhone(phone);
        public string MetricText { get; } = metricText;
        public FontWeight RankWeight => Rank <= 3 ? FontWeights.Bold : FontWeights.SemiBold;
        public Brush RankBrush => Rank switch
        {
            1 => GoldBrush,
            2 => SilverBrush,
            3 => BronzeBrush,
            _ => NormalBrush
        };
    }
}
