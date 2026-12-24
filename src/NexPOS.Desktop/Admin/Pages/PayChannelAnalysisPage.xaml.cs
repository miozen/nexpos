using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.Finance;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PayChannelAnalysisPage : UserControl, IAdminPage
{
    private readonly FinanceAnalyticsService _finance;
    private readonly CurrentUserSession _session;

    public PayChannelAnalysisPage(FinanceAnalyticsService finance, CurrentUserSession session)
    {
        InitializeComponent();
        _finance = finance;
        _session = session;
        EndDatePicker.SelectedDate = DateTime.Today;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6);
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeyPayChannelAnalysis;
    public bool HasUnsavedChanges => false;
    public string UnsavedChangesMessage => string.Empty;
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-6);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        try
        {
            PayChannelAnalysisDto dto;
            using (_session.BeginAdminScope())
            {
                dto = await _finance.GetPayChannelAnalysisAsync(start, end);
            }

            TotalHeaderText.Text = $"区间合计：¥{dto.TotalAmount:N2}";
            ChannelGrid.ItemsSource = dto.Channels;
            ChannelBarsList.ItemsSource = dto.Channels.Select((c, idx) => new ChannelBarRow
            {
                ChannelName = c.ChannelName,
                SharePercent = (double)c.SharePercent,
                SummaryText = $"¥{c.Amount:N2}（{c.SharePercent:0.#}%）",
                BarBrush = new SolidColorBrush(NebulaChartRenderer.Palette[idx % NebulaChartRenderer.Palette.Length])
            }).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载支付渠道分析失败：{ex.Message}");
        }
    }

    private void On7DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-6); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void On30DaysClick(object sender, RoutedEventArgs e) { StartDatePicker.SelectedDate = DateTime.Today.AddDays(-29); EndDatePicker.SelectedDate = DateTime.Today; _ = LoadAsync(); }
    private void OnThisMonthClick(object sender, RoutedEventArgs e) { var t = DateTime.Today; StartDatePicker.SelectedDate = new DateTime(t.Year, t.Month, 1); EndDatePicker.SelectedDate = t; _ = LoadAsync(); }
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private sealed class ChannelBarRow
    {
        public string ChannelName { get; init; } = string.Empty;
        public double SharePercent { get; init; }
        public string SummaryText { get; init; } = string.Empty;
        public Brush BarBrush { get; init; } = Brushes.CornflowerBlue;
    }
}
