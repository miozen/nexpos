using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class BrandEditorWindow : Window
{
    private readonly ProductBrandView? _original;

    public BrandEditorWindow(ProductBrandView? original, IReadOnlyList<MemberLevelView> levels)
    {
        InitializeComponent();
        _original = original;
        TitleText.Text = original is null ? "新增品牌" : $"编辑品牌：{original.Name}";

        OpenLevelsBox.ItemsSource = levels;
        CouponEnabledBox.IsChecked = original?.CouponEnabled ?? false;
        if (original is not null)
        {
            NameBox.Text = original.Name;
            LogoBox.Text = original.Logo ?? string.Empty;
            DescriptionBox.Text = original.Description ?? string.Empty;

            var openCodes = (original.LevelCodes ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var item in OpenLevelsBox.ItemsSource.Cast<MemberLevelView>().Where(x => openCodes.Contains(x.LevelCode)))
            {
                OpenLevelsBox.SelectedItems.Add(item);
            }
        }
    }

    public CreateProductBrandRequest CreateRequest => new(NameBox.Text.Trim(), NullIfEmpty(LogoBox.Text), NullIfEmpty(DescriptionBox.Text));

    public UpdateProductBrandRequest UpdateRequest => new(NameBox.Text.Trim(), NullIfEmpty(LogoBox.Text), NullIfEmpty(DescriptionBox.Text));

    public SetBrandPricingRequest PricingRequest => new(
        CouponEnabledBox.IsChecked == true,
        string.Join(',', OpenLevelsBox.SelectedItems.Cast<MemberLevelView>().Select(x => x.LevelCode)));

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
}
