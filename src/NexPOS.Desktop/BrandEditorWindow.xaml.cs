using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class BrandEditorWindow : Window
{
    private readonly List<OpenLevelCheckItem> _levelItems;

    public BrandEditorWindow(ProductBrandView? original, IReadOnlyList<MemberLevelView> levels)
    {
        InitializeComponent();
        TitleText.Text = original is null ? "新增品牌" : $"编辑品牌：{original.Name}";

        var openCodes = (original?.LevelCodes ?? string.Empty)
            .Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _levelItems = levels.Select(x => new OpenLevelCheckItem
        {
            LevelCode = x.LevelCode,
            DisplayName = string.IsNullOrWhiteSpace(x.DisplayName) ? x.LevelCode : x.DisplayName,
            IsSelected = openCodes.Contains(x.LevelCode)
        }).ToList();

        OpenLevelsItems.ItemsSource = _levelItems;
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
