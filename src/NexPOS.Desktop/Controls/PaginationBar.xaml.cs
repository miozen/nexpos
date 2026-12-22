using System.Windows;
using System.Windows.Controls;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 公共分页组件（UI-012）：默认每页 50 条，支持 20 / 50 / 100 / 200 条切换。
/// </summary>
public partial class PaginationBar : UserControl
{
    public static readonly int[] DefaultPageSizeOptions = [20, 50, 100, 200];

    private bool _suppressSelectionChanged;

    public PaginationBar()
    {
        InitializeComponent();
        _suppressSelectionChanged = true;
        PageSizeCombo.ItemsSource = DefaultPageSizeOptions.Select(x => $"{x} 条/页").ToList();
        PageSizeCombo.SelectedIndex = Array.IndexOf(DefaultPageSizeOptions, 50);
        _suppressSelectionChanged = false;
        UpdateVisualState();
    }

    public int CurrentPage { get; private set; } = 1;
    public int PageSize { get; private set; } = 50;
    public int TotalCount { get; private set; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)Math.Max(1, PageSize)));

    public event Action<int, int>? PageChanged;

    public void Update(int currentPage, int pageSize, int totalCount)
    {
        TotalCount = Math.Max(0, totalCount);
        PageSize = DefaultPageSizeOptions.Contains(pageSize) ? pageSize : 50;
        CurrentPage = Math.Clamp(currentPage, 1, TotalPages);

        _suppressSelectionChanged = true;
        var idx = Array.IndexOf(DefaultPageSizeOptions, PageSize);
        if (idx >= 0)
        {
            PageSizeCombo.SelectedIndex = idx;
        }
        _suppressSelectionChanged = false;

        UpdateVisualState();
    }

    private void UpdateVisualState()
    {
        PageIndicatorText.Text = $"第 {CurrentPage} / {TotalPages} 页";
        TotalCountText.Text = $"共 {TotalCount} 条";
        FirstButton.IsEnabled = CurrentPage > 1;
        PrevButton.IsEnabled = CurrentPage > 1;
        NextButton.IsEnabled = CurrentPage < TotalPages;
        LastButton.IsEnabled = CurrentPage < TotalPages;
        // D-033 / C-10：单页可完整展示时自动隐藏分页条，需分页时自动显示
        Visibility = TotalPages > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFirstClick(object sender, RoutedEventArgs e) => NavigateTo(1);
    private void OnPrevClick(object sender, RoutedEventArgs e) => NavigateTo(CurrentPage - 1);
    private void OnNextClick(object sender, RoutedEventArgs e) => NavigateTo(CurrentPage + 1);
    private void OnLastClick(object sender, RoutedEventArgs e) => NavigateTo(TotalPages);

    private void OnPageSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged || PageSizeCombo.SelectedIndex < 0)
        {
            return;
        }

        var nextSize = DefaultPageSizeOptions[PageSizeCombo.SelectedIndex];
        if (nextSize == PageSize)
        {
            return;
        }

        PageSize = nextSize;
        CurrentPage = 1;
        UpdateVisualState();
        PageChanged?.Invoke(CurrentPage, PageSize);
    }

    private void NavigateTo(int targetPage)
    {
        var clamped = Math.Clamp(targetPage, 1, TotalPages);
        if (clamped == CurrentPage)
        {
            return;
        }

        CurrentPage = clamped;
        UpdateVisualState();
        PageChanged?.Invoke(CurrentPage, PageSize);
    }
}
