using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Marketing;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

public partial class CouponRulePage : UserControl, IAdminPage
{
    private readonly MarketingCouponService _marketingService;
    private readonly MemberManagementService _memberService;
    private readonly CurrentUserSession _session;
    private readonly AdminWorkspaceStateStore _stateStore;

    private List<CouponRuleSummaryDto> _allItems = [];
    private int _currentPage = 1;
    private int _pageSize = 50;

    public CouponRulePage(
        MarketingCouponService marketingService,
        MemberManagementService memberService,
        CurrentUserSession session,
        AdminWorkspaceStateStore stateStore)
    {
        InitializeComponent();
        _marketingService = marketingService;
        _memberService = memberService;
        _session = session;
        _stateStore = stateStore;

        KeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = LoadAsync(); };
        KeywordBox.Cleared += () => { _currentPage = 1; _ = LoadAsync(); };
        Pager.PageChanged += OnPageChanged;
        GridStateOverlay.RetryRequested += () => _ = LoadAsync();

        DataGridRowInteractions.Attach(
            RulesGrid,
            item => { if (CanManage && item is CouponRuleRow r) OpenEditor(r.Source); },
            item =>
            {
                if (item is not CouponRuleRow r || !CanManage) return null;
                return DataGridRowInteractions.CreateMenu(
                    DataGridRowInteractions.CreateItem("批量发券", () => OpenBatchIssue(r.Source.Id)),
                    DataGridRowInteractions.CreateItem("编辑", () => OpenEditor(r.Source)),
                    DataGridRowInteractions.CreateItem("删除", () => _ = DeleteAsync(r.Source), isDanger: true));
            });

        Loaded += async (_, _) =>
        {
            AddButton.IsEnabled = BatchIssueButton.IsEnabled = CanManage;
            await LoadAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeyCouponRules;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() => Pager.PageChanged -= OnPageChanged;

    private bool CanManage =>
        _session.HasAdminPermission(PermissionCatalog.OrderList) ||
        _session.HasAdminPermission(PermissionCatalog.MemberEdit);

    private async Task LoadAsync()
    {
        GridStateOverlay.ShowLoading("正在加载满减券规则...");
        try
        {
            var tag = (StatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            bool? enabled = tag switch
            {
                "ENABLED" => true,
                "DISABLED" => false,
                _ => null
            };

            using (_session.BeginAdminScope())
            {
                _allItems = await _marketingService.ListCouponRulesAsync(KeywordBox.Text.Trim(), enabled);
            }

            BindPage();
        }
        catch (Exception ex)
        {
            RulesGrid.ItemsSource = Array.Empty<CouponRuleRow>();
            GridStateOverlay.ShowError("加载满减券规则失败", ex.Message, showRetry: true);
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
    }

    private void BindPage()
    {
        var total = _allItems.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)_pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);
        var pageItems = _allItems.Skip((_currentPage - 1) * _pageSize).Take(_pageSize).Select(x => new CouponRuleRow(x)).ToList();
        RulesGrid.ItemsSource = pageItems;
        Pager.Update(_currentPage, _pageSize, total);

        if (pageItems.Count == 0)
            GridStateOverlay.ShowEmpty("暂无满减券规则", "点击右上角「新增」创建门店满减券规则。");
        else
            GridStateOverlay.Hide();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _currentPage = 1;
        _ = LoadAsync();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) { _currentPage = 1; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void OnPageChanged(int page, int pageSize) { _currentPage = page; _pageSize = pageSize; BindPage(); }
    private void OnAddClick(object sender, RoutedEventArgs e) => OpenEditor(null);
    private void OnBatchIssueClick(object sender, RoutedEventArgs e) => OpenBatchIssue(null);

    private void OnIssueRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CouponRuleRow row }) OpenBatchIssue(row.Source.Id);
    }

    private void OnEditRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CouponRuleRow row }) OpenEditor(row.Source);
    }

    private void OnDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CouponRuleRow row }) _ = DeleteAsync(row.Source);
    }

    private void OpenEditor(CouponRuleSummaryDto? existing)
    {
        var win = new CouponRuleEditorWindow(_marketingService, _session, existing)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true)
        {
            FeedbackBar.Show(FeedbackLevel.Success, existing is null ? "已新增满减券规则。" : "已更新满减券规则。");
            _ = LoadAsync();
        }
    }

    private void OpenBatchIssue(long? ruleId)
    {
        var win = new BatchIssueVoucherWindow(_marketingService, _memberService, _session, preselectedRuleId: ruleId)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true && win.Result is not null)
        {
            FeedbackBar.Show(FeedbackLevel.Success, $"批量发券完成（批次 {win.Result.BatchNo}）：已向 {win.Result.MemberCount} 位会员发放共 {win.Result.TotalCouponsIssued} 张满减券。");
            _ = LoadAsync();
        }
    }

    private async Task DeleteAsync(CouponRuleSummaryDto rule)
    {
        if (!NebulaConfirmDialog.Confirm(
            Window.GetWindow(this),
            "删除确认",
            $"确定删除满减券规则【{rule.Name}】吗？\n若该规则已关联历史领券记录，系统将阻止删除并建议改用停用。",
            "确认删除",
            isDanger: true))
        {
            return;
        }

        try
        {
            using (_session.BeginAdminScope())
            {
                await _marketingService.DeleteCouponRuleAsync(rule.Id);
            }
            FeedbackBar.Show(FeedbackLevel.Success, $"已删除满减券规则【{rule.Name}】。");
            await LoadAsync();
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"删除满减券规则失败：{ex.Message}");
        }
    }

    private sealed class CouponRuleRow
    {
        public CouponRuleRow(CouponRuleSummaryDto source) => Source = source;
        public CouponRuleSummaryDto Source { get; }
        public string Name => Source.Name;
        public string ThresholdText => Source.ThresholdText;
        public string DiscountText => Source.DiscountText;
        public string ValidDaysText => Source.ValidDays > 0 ? $"{Source.ValidDays} 天" : "永久";
        public string UnusedIssuedText => $"{Source.UnusedIssuedCount} 张";
        public string StatusText => Source.StatusText;
        public string Remark => Source.Remark ?? string.Empty;
    }
}
