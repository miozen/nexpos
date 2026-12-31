using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 全局统一模糊搜索框（D-031 / D-037）：
/// 所有后台列表页统一使用此控件执行单框跨字段模糊搜索，支持输入即时防抖筛选、占位提示、一键清空与回车立即触发。
/// </summary>
public partial class UnifiedSearchBox : UserControl
{
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.Register(
            nameof(Placeholder),
            typeof(string),
            typeof(UnifiedSearchBox),
            new PropertyMetadata("输入关键词模糊搜索...", OnPlaceholderChanged));

    private readonly DispatcherTimer _debounceTimer;
    private bool _suppressAutoSearch;

    public UnifiedSearchBox()
    {
        InitializeComponent();
        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            if (!IsLoaded) return;
            if (string.IsNullOrEmpty(InnerTextBox.Text))
            {
                Cleared?.Invoke();
            }
            else
            {
                SearchSubmitted?.Invoke();
            }
        };
        Unloaded += (_, _) => _debounceTimer.Stop();
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public string Text
    {
        get => InnerTextBox.Text;
        set
        {
            _suppressAutoSearch = true;
            _debounceTimer.Stop();
            InnerTextBox.Text = value ?? string.Empty;
            _suppressAutoSearch = false;
        }
    }

    public event Action? SearchSubmitted;
    public event Action? Cleared;

    private static void OnPlaceholderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UnifiedSearchBox box)
        {
            box.PlaceholderTextBlock.Text = e.NewValue as string ?? string.Empty;
        }
    }

    private void OnInnerTextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(InnerTextBox.Text);
        PlaceholderTextBlock.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        if (!_suppressAutoSearch && IsLoaded)
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
    }

    private void OnInnerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _debounceTimer.Stop();
            SearchSubmitted?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(InnerTextBox.Text))
        {
            ClearAndNotify();
            e.Handled = true;
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => ClearAndNotify();

    private void ClearAndNotify()
    {
        _suppressAutoSearch = true;
        _debounceTimer.Stop();
        InnerTextBox.Text = string.Empty;
        _suppressAutoSearch = false;
        InnerTextBox.Focus();
        Cleared?.Invoke();
    }
}
