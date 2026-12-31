using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NexPOS.Application.Members;
using NexPOS.Desktop.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Pos;

/// <summary>
/// 旧版 BottomConsole 会员弹窗的 WPF 实现：输入 4 位以上数字或任意姓名/字母即自动候选，
/// 上下键选择、回车确认、双击选中，候选列表浮在内容之上而不下压列表。
/// </summary>
public partial class MemberPickerDialog : Window
{
    private sealed class Candidate(MemberView member)
    {
        public MemberView Member { get; } = member;
        public string Name => Member.Name;
        public string Phone => string.IsNullOrWhiteSpace(Member.Phone) ? "无手机号" : Member.Phone;
        public string LevelDesc => Member.BrandLevelDesc.Count == 0
            ? "普通会员"
            : string.Join("  ", Member.BrandLevelDesc.Select(x => $"{x.Key} {x.Value}"));
        public string BalanceText => $"余额 ¥{Member.Balance:N2}";
        public string CouponText => $"会员券 ¥{Member.Coupon:N2}";
        public string VoucherText => $"满减券 {Member.VoucherCount}张";
    }

    private readonly MemberManagementService _memberService;
    private readonly DispatcherTimer _searchTimer;
    private int _generation;
    private List<Candidate> _candidates = [];

    public MemberView? SelectedMember { get; private set; }

    public MemberPickerDialog(MemberManagementService memberService)
    {
        InitializeComponent();
        _memberService = memberService;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += OnSearchTimerTick;
        Loaded += (_, _) => SearchBox.Focus();
        Closed += (_, _) => _searchTimer.Stop();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        };
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        => ScheduleSearch();

    private void ScheduleSearch()
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        var keyword = SearchBox.Text.Trim();
        var generation = ++_generation;

        if (!MemberQuickSearchPolicy.ShouldSearch(keyword))
        {
            _candidates = [];
            CandidateList.ItemsSource = _candidates;
            StatusText.Text = keyword.Length == 0 ? string.Empty : "请输入 4 位以上数字";
            return;
        }

        try
        {
            var members = await _memberService.SearchMembersAsync(keyword);
            if (generation != _generation)
            {
                return;
            }

            _candidates = members.Select(x => new Candidate(x)).ToList();
            CandidateList.ItemsSource = _candidates;
            CandidateList.SelectedIndex = _candidates.Count > 0 ? 0 : -1;
            if (CandidateList.SelectedItem is not null) CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            StatusText.Text = _candidates.Count == 0 ? "没有匹配的会员" : $"共 {_candidates.Count} 位匹配会员";
        }
        catch (BusinessException ex)
        {
            if (generation != _generation)
            {
                return;
            }
            _candidates = [];
            CandidateList.ItemsSource = _candidates;
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            if (generation != _generation)
            {
                return;
            }
            _candidates = [];
            CandidateList.ItemsSource = _candidates;
            StatusText.Text = $"搜索会员失败：{ex.Message}";
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            CandidateList.SelectedIndex = MemberQuickSearchPolicy.MoveIndex(
                CandidateList.SelectedIndex, 1, _candidates.Count);
            if (CandidateList.SelectedItem is not null) CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            CandidateList.SelectedIndex = MemberQuickSearchPolicy.MoveIndex(
                CandidateList.SelectedIndex, -1, _candidates.Count);
            if (CandidateList.SelectedItem is not null) CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            SelectCurrent();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
    }

    private void OnCandidateKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            CandidateList.SelectedIndex = MemberQuickSearchPolicy.MoveIndex(
                CandidateList.SelectedIndex, 1, _candidates.Count);
            if (CandidateList.SelectedItem is not null) CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            CandidateList.SelectedIndex = MemberQuickSearchPolicy.MoveIndex(
                CandidateList.SelectedIndex, -1, _candidates.Count);
            if (CandidateList.SelectedItem is not null) CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            SelectCurrent();
            e.Handled = true;
        }
    }

    private void OnCandidateDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CandidateList.SelectedItem is Candidate candidate)
        {
            SelectedMember = candidate.Member;
            DialogResult = true;
            Close();
        }
    }

    private void SelectCurrent()
    {
        if (CandidateList.SelectedItem is not Candidate candidate)
        {
            StatusText.Text = "请先选择一名会员";
            return;
        }

        SelectedMember = candidate.Member;
        DialogResult = true;
        Close();
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => SelectCurrent();

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
