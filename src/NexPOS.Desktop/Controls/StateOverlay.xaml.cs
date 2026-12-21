using System.Windows;
using System.Windows.Controls;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 公共加载 / 空数据 / 错误状态覆盖层（UI-019 / UI-020）。
/// </summary>
public partial class StateOverlay : UserControl
{
    public StateOverlay()
    {
        InitializeComponent();
    }

    public event Action? RetryRequested;

    public void ShowLoading(string title = "正在加载数据...", string? detail = null)
    {
        LoadingBar.Visibility = Visibility.Visible;
        TitleText.Text = title;
        DetailText.Text = detail ?? string.Empty;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    public void ShowEmpty(string title = "暂无数据", string? detail = null)
    {
        LoadingBar.Visibility = Visibility.Collapsed;
        TitleText.Text = title;
        DetailText.Text = detail ?? string.Empty;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    public void ShowError(string title, string detail, bool showRetry = true)
    {
        LoadingBar.Visibility = Visibility.Collapsed;
        TitleText.Text = title;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    public void Hide() => Visibility = Visibility.Collapsed;

    private void OnRetryClick(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
}
