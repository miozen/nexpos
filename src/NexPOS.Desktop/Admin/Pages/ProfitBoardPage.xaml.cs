using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class ProfitBoardPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;

    public ProfitBoardPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29);
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyProfitBoard;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-29);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            List<ProfitRankingItemDto> list;
            using (_session.BeginAdminScope())
            {
                list = await _finance.GetProfitRankingAsync(start, end);
            }

            RankingGrid.ItemsSource = list;
            BarsHeaderText.Text = $"毛利贡献 Top 50 可视化排行（共 {list.Count} 款）";
            TableHeaderText.Text = $"商品毛利贡献明细表（Top 50 · 当前共 {list.Count} 款）";

            var maxProfit = list.Select(x => x.TotalProfit).DefaultIfEmpty(0m).Max();
            if (maxProfit <= 0m) maxProfit = 1m;
            TopBarsList.ItemsSource = list.Select(x => new ProfitBarRow
            {
                Name = $"{x.Rank}. {x.GoodsName}",
                ProfitText = $"¥{x.TotalProfit:N2}",
                Percent = (double)Math.Max(0m, Math.Min(100m, x.TotalProfit / maxProfit * 100m))
            }).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载毛利排行失败：{ex.Message}");
        }
    }

    private void SetQuickButtonActive(Button? active)
    {
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        Btn7Days.Style = ReferenceEquals(active, Btn7Days) ? soft : outline;
        Btn30Days.Style = ReferenceEquals(active, Btn30Days) ? soft : outline;
        Btn90Days.Style = ReferenceEquals(active, Btn90Days) ? soft : outline;
        BtnAll.Style = ReferenceEquals(active, BtnAll) ? soft : outline;
    }

    private void On7DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn7Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn30Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On90DaysClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(Btn90Days); StartDatePicker.SelectedDate = DateTime.Today.AddDays(-89); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnAllClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(BtnAll); StartDatePicker.SelectedDate = new DateTime(2000, 1, 1); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) { SetQuickButtonActive(null); _ = LoadAsync(); }

    private sealed class ProfitBarRow
    {
        public string Name { get; init; } = string.Empty;
        public string ProfitText { get; init; } = string.Empty;
        public double Percent { get; init; }
    }
}
