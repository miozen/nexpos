using System.Globalization;
using System.Windows;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Marketing;

public partial class BatchIssueVoucherWindow : Window
{
    private readonly MarketingCouponService _marketingService;
    private readonly MemberManagementService _memberService;
    private readonly CurrentUserSession _session;
    private readonly long? _preselectedRuleId;
    private readonly HashSet<long> _preselectedMemberIds;

    private List<MemberCheckRow> _allMembers = [];

    public BatchIssueVoucherResult? Result { get; private set; }

    public BatchIssueVoucherWindow(
        MarketingCouponService marketingService,
        MemberManagementService memberService,
        CurrentUserSession session,
        long? preselectedRuleId = null,
        IEnumerable<long>? preselectedMemberIds = null,
        string? defaultRemark = null)
    {
        InitializeComponent();
        _marketingService = marketingService;
        _memberService = memberService;
        _session = session;
        _preselectedRuleId = preselectedRuleId;
        _preselectedMemberIds = preselectedMemberIds is null ? [] : [.. preselectedMemberIds];

        if (!string.IsNullOrWhiteSpace(defaultRemark))
        {
            RemarkBox.Text = defaultRemark;
        }

        MemberSearchBox.SearchSubmitted += ApplyMemberFilter;
        MemberSearchBox.Cleared += ApplyMemberFilter;
        Loaded += async (_, _) => await LoadDataAsync();
    }

    private async Task LoadDataAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var rules = await _marketingService.ListCouponRulesAsync(enabledFilter: true);
                RuleCombo.ItemsSource = rules;
                if (_preselectedRuleId.HasValue)
                {
                    RuleCombo.SelectedItem = rules.FirstOrDefault(r => r.Id == _preselectedRuleId.Value) ?? rules.FirstOrDefault();
                }
                else if (rules.Count > 0)
                {
                    RuleCombo.SelectedIndex = 0;
                }

                var page = await _memberService.ListMembersAsync(new MemberQuery(null, null, null, null, 1, 200));
                _allMembers = page.Items
                    .Select(m => new MemberCheckRow
                    {
                        Id = m.Id,
                        Name = m.Name,
                        Phone = m.Phone,
                        VoucherCount = m.VoucherCount,
                        IsSelected = _preselectedMemberIds.Contains(m.Id)
                    })
                    .ToList();
            }

            ApplyMemberFilter();
            UpdateSelectedSummary();
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"加载数据失败：{ex.Message}";
        }
    }

    private void ApplyMemberFilter()
    {
        var kw = MemberSearchBox.Text.Trim();
        var visible = string.IsNullOrWhiteSpace(kw)
            ? _allMembers
            : _allMembers.Where(m =>
                m.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                m.Phone.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        MembersGrid.ItemsSource = visible;
    }

    private void UpdateSelectedSummary()
    {
        var count = _allMembers.Count(m => m.IsSelected);
        SelectedSummaryText.Text = $"已选 {count} 人";
    }

    private void OnSelectionCheckChanged(object sender, RoutedEventArgs e) => UpdateSelectedSummary();

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (MembersGrid.ItemsSource is IEnumerable<MemberCheckRow> visible)
        {
            foreach (var row in visible) row.IsSelected = true;
            MembersGrid.Items.Refresh();
            UpdateSelectedSummary();
        }
    }

    private void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in _allMembers) row.IsSelected = false;
        MembersGrid.Items.Refresh();
        UpdateSelectedSummary();
    }

    private async void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (RuleCombo.SelectedItem is not CouponRuleSummaryDto rule)
        {
            ErrorText.Text = "请先选择要发放的满减券规则。";
            return;
        }

        if (!int.TryParse(QuantityBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) || qty <= 0)
        {
            ErrorText.Text = "请输入大于 0 的发放张数。";
            return;
        }

        var selectedIds = _allMembers.Where(m => m.IsSelected).Select(m => m.Id).ToList();
        if (selectedIds.Count == 0)
        {
            ErrorText.Text = "请至少勾选 1 位目标会员。";
            return;
        }

        if (!NebulaConfirmDialog.Confirm(
            this,
            "批量发券确认",
            $"确定向已选 {selectedIds.Count} 位会员每人发放 {qty} 张【{rule.Name}】（共计 {selectedIds.Count * qty} 张）吗？",
            "确认发放"))
        {
            return;
        }

        SubmitButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                Result = await _marketingService.BatchIssueVouchersAsync(new BatchIssueVoucherRequest(
                    selectedIds, rule.Id, qty, RemarkBox.Text.Trim(), _session.AdminUser?.Username));
            }

            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"批量发放失败：{ex.Message}";
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }

    private sealed class MemberCheckRow
    {
        public long Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Phone { get; init; } = string.Empty;
        public int VoucherCount { get; init; }
        public bool IsSelected { get; set; }
        public string VoucherCountText => $"{VoucherCount} 张";
    }
}
