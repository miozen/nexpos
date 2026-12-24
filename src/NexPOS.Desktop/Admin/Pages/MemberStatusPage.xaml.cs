using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Marketing;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.3 会员状态（1:1 对齐旧版沉睡召回雷达：30 / 90 / 180 / 365 天四档切换 + 历史消费总额 LTV）。
/// </summary>
public partial class MemberStatusPage : UserControl, IAdminPage
{
    private static readonly int[] ThresholdDays = [30, 90, 180, 365];

    private readonly MemberManagementService _memberService;
    private readonly MarketingCouponService? _marketingService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private MemberCatalogView _catalog = new([], []);
    private List<MemberView> _allDormant = [];
    private int _selectedDaysIndex;
    private int _currentPage = 1;
    private int _pageSize = 50;

    public MemberStatusPage(
        MemberManagementService memberService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore,
        MarketingCouponService? marketingService = null)
    {
        InitializeComponent();
        _memberService = memberService;
        _marketingService = marketingService;
        _session = session;
        _stateStore = stateStore;

        RestoreState();
        UpdateCardSelectionVisuals();
        KeywordBox.SearchSubmitted += () => { _currentPage = 1; BindFiltered(); };
        KeywordBox.Cleared += () => { _currentPage = 1; BindFiltered(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            DormantGrid,
            item =>
            {
                if (item is DormantMemberRow row)
                {
                    if (CanEdit) _ = EditMemberAsync(row.Id);
                    else if (CanView) OpenProfile(row.Id);
                }
            },
            item =>
            {
                if (item is not DormantMemberRow row) return null;
                var items = new List<object>();
                if (CanView)
                {
                    items.Add(DataGridRowInteractions.CreateItem("查看画像详情", () => OpenProfile(row.Id)));
                }

                if (CanEdit)
                {
                    items.Add(DataGridRowInteractions.CreateItem("编辑", () => _ = EditMemberAsync(row.Id)));
                }

                return items.Count > 0 ? DataGridRowInteractions.CreateMenu(items.ToArray()) : null;
            });

        Loaded += async (_, _) =>
        {
            ApplyPermissions();
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyMemberStatus;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;

    public void SaveState(AdminWorkspaceStateStore store)
    {
        store.Set(PageKey, new MemberStatusPageState(
            KeywordBox.Text.Trim(),
            _selectedDaysIndex,
            _currentPage,
            _pageSize));
    }

    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private void RestoreState()
    {
        var saved = _stateStore.Get<MemberStatusPageState>(PageKey);
        if (saved is null) return;
        KeywordBox.Text = saved.Keyword;
        _selectedDaysIndex = Math.Clamp(saved.DaysIndex, 0, ThresholdDays.Length - 1);
        _currentPage = Math.Max(1, saved.Page);
        _pageSize = PaginationBar.DefaultPageSizeOptions.Contains(saved.PageSize) ? saved.PageSize : 50;
    }

    private bool CanView => _session.HasAdminPermission(PermissionCatalog.MemberView);
    private bool CanEdit => _session.HasAdminPermission(PermissionCatalog.MemberEdit);

    private void ApplyPermissions()
    {
        SearchButton.IsEnabled = RefreshButton.IsEnabled = CanView;
    }

    private int SelectedDays => ThresholdDays[Math.Clamp(_selectedDaysIndex, 0, ThresholdDays.Length - 1)];

    private void UpdateCardSelectionVisuals()
    {
        var cards = new[] { Card30, Card90, Card180, Card365 };
        var activeBorder = TryFindResource("BrandPrimaryBrush") as Brush ?? Brushes.SteelBlue;
        var activeBg = TryFindResource("NavSelectedBrush") as Brush ?? Brushes.AliceBlue;
        var normalBorder = TryFindResource("BorderLightBrush") as Brush ?? Brushes.LightGray;
        var normalBg = TryFindResource("SurfaceBrush") as Brush ?? Brushes.White;

        for (var i = 0; i < cards.Length; i++)
        {
            var isSelected = i == _selectedDaysIndex;
            cards[i].BorderBrush = isSelected ? activeBorder : normalBorder;
            cards[i].BorderThickness = new Thickness(isSelected ? 2 : 1);
            cards[i].Background = isSelected ? activeBg : normalBg;
        }
    }

    private void OnRadarCardClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || !int.TryParse(border.Tag?.ToString(), out var days)) return;
        var idx = Array.IndexOf(ThresholdDays, days);
        if (idx < 0 || idx == _selectedDaysIndex) return;

        _selectedDaysIndex = idx;
        _currentPage = 1;
        UpdateCardSelectionVisuals();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading($"正在扫描 {SelectedDays} 天未到店沉睡会员...");
        try
        {
            using (_session.BeginAdminScope())
            {
                _catalog = await _memberService.GetCatalogAsync();
                _allDormant = await _memberService.GetDormantAsync(SelectedDays);
            }

            BindFiltered();
        }
        catch (BusinessException ex)
        {
            DormantGrid.ItemsSource = Array.Empty<DormantMemberRow>();
            GridStateOverlay.ShowError("无法加载会员状态", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            DormantGrid.ItemsSource = Array.Empty<DormantMemberRow>();
            GridStateOverlay.ShowError("加载会员状态失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, $"加载失败：{ex.Message}");
        }
    }

    private void BindFiltered()
    {
        var kw = KeywordBox.Text.Trim();
        var filtered = _allDormant
            .Where(x => string.IsNullOrWhiteSpace(kw)
                || x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || x.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(x.Remark) && x.Remark.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);

        var rows = filtered
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .Select(x => new DormantMemberRow(x))
            .ToList();

        DormantGrid.ItemsSource = rows;
        Pager.Update(_currentPage, _pageSize, total);
        SaveState(_stateStore);

        if (rows.Count == 0)
        {
            GridStateOverlay.ShowEmpty("暂无沉睡会员", $"当前没有 {SelectedDays} 天未到店的流失预警会员。");
        }
        else
        {
            GridStateOverlay.Hide();
        }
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

    private void OnBatchRecallClick(object sender, RoutedEventArgs e)
    {
        if (_marketingService is null)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "营销服务未注入，无法执行批量发券。");
            return;
        }

        var dormantIds = _allDormant.Select(m => m.Id).ToList();
        var win = new BatchIssueVoucherWindow(
            _marketingService,
            _memberService,
            _session,
            preselectedMemberIds: dormantIds,
            defaultRemark: $"沉睡召回（{ThresholdDays[_selectedDaysIndex]}天未到店）")
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true && win.Result is not null)
        {
            FeedbackBar.Show(FeedbackLevel.Success, $"沉睡召回发券完成（批次 {win.Result.BatchNo}）：已向 {win.Result.MemberCount} 位会员发放 {win.Result.TotalCouponsIssued} 张满减券。");
            _ = LoadAsync();
        }
    }

    private void OnDetailRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is DormantMemberRow row)
        {
            OpenProfile(row.Id);
        }
    }

    private async void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is DormantMemberRow row)
        {
            await EditMemberAsync(row.Id);
        }
    }

    private async Task EditMemberAsync(long memberId)
    {
        if (!CanEdit)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "当前账号没有编辑会员资料的权限。", autoHide: true);
            return;
        }

        try
        {
            MemberView? detail;
            using (_session.BeginAdminScope())
            {
                detail = await _memberService.GetDetailAsync(memberId);
            }

            if (detail is null)
            {
                FeedbackBar.Show(FeedbackLevel.Warning, "该会员不存在或已被删除。", autoHide: true);
                return;
            }

            var editor = new MemberEditorWindow(detail, _catalog) { Owner = Window.GetWindow(this) };
            if (editor.ShowDialog() != true || editor.Request is null) return;

            using (_session.BeginAdminScope())
            {
                await _memberService.UpsertAsync(editor.Request);
            }

            FeedbackBar.Show(FeedbackLevel.Success, $"会员「{detail.Name}」资料已更新。", autoHide: true);
            await LoadAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存失败：{ex.Message}");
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

    private sealed class DormantMemberRow(MemberView member)
    {
        public long Id => member.Id;
        public string Name => member.Name;
        public string Phone => member.Phone;
        public decimal ConsumeAmount => member.ConsumeAmount;
        public decimal Balance => member.Balance;
        public decimal Coupon => member.Coupon;
        public int ConsumeTimes => member.ConsumeTimes;
        public string LastVisitText => member.LastVisitTime.HasValue
            ? member.LastVisitTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : "从未到店";
    }
}
