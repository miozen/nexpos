using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Inventory;

namespace NexPOS.Desktop.Inventory;

/// <summary>
/// 旧版 SmartGoodsSelector 的 WPF 等价物：聚焦不联想、输入联想、回车精确匹配、点选回填条码。
/// </summary>
public partial class SmartGoodsSelector : UserControl
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(SmartGoodsSelector),
        new PropertyMetadata(string.Empty, OnPlaceholderChanged));

    public static readonly DependencyProperty SuggestionsProperty = DependencyProperty.Register(
        nameof(Suggestions), typeof(IReadOnlyList<GoodsPickView>), typeof(SmartGoodsSelector),
        new PropertyMetadata(Array.Empty<GoodsPickView>()));

    private bool _suppressTextChanged;

    public SmartGoodsSelector()
    {
        InitializeComponent();
        UpdatePlaceholder();
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public IReadOnlyList<GoodsPickView> Suggestions
    {
        get => (IReadOnlyList<GoodsPickView>)GetValue(SuggestionsProperty);
        set => SetValue(SuggestionsProperty, value);
    }

    /// <summary>旧版 /pos/goods 查询的 Application 层等价委托。</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<GoodsPickView>>>? SearchAsync { get; set; }

    public string Text
    {
        get => InputBox.Text;
        set
        {
            _suppressTextChanged = true;
            InputBox.Text = value ?? string.Empty;
            _suppressTextChanged = false;
            UpdatePlaceholder();
        }
    }

    public event EventHandler<GoodsPickView>? GoodsSelected;
    public event EventHandler<string>? SearchRequested;
    public event EventHandler<string>? Notification;

    public void Reset()
    {
        Text = string.Empty;
        Suggestions = Array.Empty<GoodsPickView>();
        SuggestionPopup.IsOpen = false;
        SuggestionList.SelectedItem = null;
    }

    public void FocusInput() => InputBox.Focus();

    private static void OnPlaceholderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((SmartGoodsSelector)d).UpdatePlaceholder();

    private void UpdatePlaceholder()
    {
        var hasText = !string.IsNullOrEmpty(InputBox.Text);
        PlaceholderText.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        Reset();
        InputBox.Focus();
    }

    private int _searchGeneration;

    private async void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePlaceholder();
        var gen = ++_searchGeneration;
        if (_suppressTextChanged)
        {
            return;
        }

        var keyword = InputBox.Text.Trim();
        if (keyword.Length == 0 || SearchAsync is null)
        {
            Suggestions = Array.Empty<GoodsPickView>();
            SuggestionPopup.IsOpen = false;
            return;
        }

        try
        {
            await Task.Delay(120);
            if (gen != _searchGeneration) return;
            var result = await SearchAsync(keyword, CancellationToken.None);
            if (gen != _searchGeneration) return;
            Suggestions = result;
            SuggestionPopup.IsOpen = result.Count > 0;
        }
        catch (Exception ex)
        {
            if (gen == _searchGeneration)
            {
                Notification?.Invoke(this, ex.Message);
            }
        }
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (Suggestions.Count == 1)
            {
                SelectGoods(Suggestions[0]);
                return;
            }

            if (Suggestions.Count > 1)
            {
                Notification?.Invoke(this, InventoryUiText.MultipleMatches);
                SuggestionPopup.IsOpen = true;
                return;
            }

            var keyword = InputBox.Text.Trim();
            if (keyword.Length > 0)
            {
                SearchRequested?.Invoke(this, keyword);
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            SuggestionPopup.IsOpen = false;
        }
    }

    private void OnSuggestionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 1 && e.AddedItems[0] is GoodsPickView goods)
        {
            SelectGoods(goods);
        }
    }

    private void SelectGoods(GoodsPickView goods)
    {
        _suppressTextChanged = true;
        InputBox.Text = goods.Barcode;
        _suppressTextChanged = false;
        UpdatePlaceholder();
        SuggestionPopup.IsOpen = false;
        GoodsSelected?.Invoke(this, goods);
    }
}
