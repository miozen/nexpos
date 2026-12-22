using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class BrandEditorWindow : Window
{
    private readonly Func<Window, Task<(IReadOnlyList<MemberLevelView> Levels, string? AddedCode)>>? _quickAddLevel;
    private readonly Func<Window, Task<IReadOnlyList<MemberLevelView>>>? _manageLevels;
    private List<OpenLevelCheckItem> _levelItems = [];

    public BrandEditorWindow(
        ProductBrandView? original,
        IReadOnlyList<MemberLevelView> levels,
        Func<Window, Task<(IReadOnlyList<MemberLevelView> Levels, string? AddedCode)>>? quickAddLevel = null,
        Func<Window, Task<IReadOnlyList<MemberLevelView>>>? manageLevels = null)
    {
        InitializeComponent();
        _quickAddLevel = quickAddLevel;
        _manageLevels = manageLevels;
        TitleText.Text = original is null ? "新增品牌" : $"编辑品牌：{original.Name}";

        if (_quickAddLevel is not null || _manageLevels is not null)
        {
            LevelActionsPanel.Visibility = Visibility.Visible;
            QuickAddLevelButton.Visibility = _quickAddLevel is not null ? Visibility.Visible : Visibility.Collapsed;
            ManageLevelsButton.Visibility = _manageLevels is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        var openCodes = (original?.LevelCodes ?? string.Empty)
            .Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        BindLevelItems(levels, openCodes);
        CouponEnabledBox.IsChecked = original?.CouponEnabled ?? false;

        if (original is not null)
        {
            NameBox.Text = original.Name;
            LogoBox.Text = original.Logo ?? string.Empty;
            DescriptionBox.Text = original.Description ?? string.Empty;
        }
    }

    public CreateProductBrandRequest CreateRequest => new(NameBox.Text.Trim(), NullIfEmpty(LogoBox.Text), NullIfEmpty(DescriptionBox.Text));

    public UpdateProductBrandRequest UpdateRequest => new(NameBox.Text.Trim(), NullIfEmpty(LogoBox.Text), NullIfEmpty(DescriptionBox.Text));

    public SetBrandPricingRequest PricingRequest => new(
        CouponEnabledBox.IsChecked == true,
        string.Join(',', _levelItems.Where(x => x.IsSelected).Select(x => x.LevelCode)));

    private void BindLevelItems(IReadOnlyList<MemberLevelView> levels, HashSet<string> selectedCodes)
    {
        _levelItems = levels.Select(x => new OpenLevelCheckItem
        {
            LevelCode = x.LevelCode,
            DisplayName = string.IsNullOrWhiteSpace(x.DisplayName) ? x.LevelCode : x.DisplayName,
            IsSelected = selectedCodes.Contains(x.LevelCode)
        }).ToList();
        OpenLevelsItems.ItemsSource = _levelItems;
    }

    private HashSet<string> CurrentSelectedCodes() =>
        _levelItems.Where(x => x.IsSelected).Select(x => x.LevelCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async void OnQuickAddLevelClick(object sender, RoutedEventArgs e)
    {
        if (_quickAddLevel is null) return;
        ErrorText.Text = string.Empty;
        try
        {
            var selected = CurrentSelectedCodes();
            var (latestLevels, addedCode) = await _quickAddLevel(this);
            if (!string.IsNullOrWhiteSpace(addedCode))
            {
                selected.Add(addedCode);
            }

            BindLevelItems(latestLevels, selected);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }

    private async void OnManageLevelsClick(object sender, RoutedEventArgs e)
    {
        if (_manageLevels is null) return;
        ErrorText.Text = string.Empty;
        try
        {
            var selected = CurrentSelectedCodes();
            var latestLevels = await _manageLevels(this);
            BindLevelItems(latestLevels, selected);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }

    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ErrorText.Text = "品牌名称不能为空。";
            return;
        }

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private sealed class OpenLevelCheckItem
    {
        public string LevelCode { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public bool IsSelected { get; set; }
    }
}
