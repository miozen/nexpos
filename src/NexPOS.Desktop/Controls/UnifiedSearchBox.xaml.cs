using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NexPOS.Desktop.Controls;

/// <summary>
/// 全局统一模糊搜索框（D-031 / UI-022）：
/// 所有后台列表页统一使用此控件执行单框跨字段模糊搜索，支持占位提示、一键清空与回车触发。
/// </summary>
public partial class UnifiedSearchBox : UserControl
{
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.Register(
            nameof(Placeholder),
            typeof(string),
            typeof(UnifiedSearchBox),
            new PropertyMetadata("输入关键词模糊搜索...", OnPlaceholderChanged));

    public UnifiedSearchBox()
    {
        InitializeComponent();
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public string Text
    {
        get => InnerTextBox.Text;
        set => InnerTextBox.Text = value ?? string.Empty;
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
    }

    private void OnInnerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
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
        InnerTextBox.Text = string.Empty;
        InnerTextBox.Focus();
        Cleared?.Invoke();
    }
}
