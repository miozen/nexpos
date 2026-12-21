using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class CategoryEditorWindow : Window
{
    private readonly ProductCategoryView? _original;

    public CategoryEditorWindow(ProductCategoryView? original)
    {
        InitializeComponent();
        _original = original;
        TitleText.Text = original is null ? "新增分类" : $"编辑分类：{original.Name}";
        if (original is not null)
        {
            NameBox.Text = original.Name;
            ParentIdBox.Text = original.ParentId.ToString();
            IconBox.Text = original.Icon ?? string.Empty;
        }
    }

    public CreateProductCategoryRequest CreateRequest => new(ParseParentId(), NameBox.Text.Trim(), NullIfEmpty(IconBox.Text));

    public UpdateProductCategoryRequest UpdateRequest => new(NameBox.Text.Trim(), NullIfEmpty(IconBox.Text));

    private long ParseParentId() => long.TryParse(ParentIdBox.Text.Trim(), out var value) && value >= 0 ? value : 0;

    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ErrorText.Text = "分类名称不能为空。";
            return;
        }

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
