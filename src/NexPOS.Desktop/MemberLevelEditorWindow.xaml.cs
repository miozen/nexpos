using System.Globalization;
using System.Windows;
using NexPOS.Application.Goods;

namespace NexPOS.Desktop;

public partial class MemberLevelEditorWindow : Window
{
    private readonly MemberLevelView? _original;

    public MemberLevelEditorWindow(MemberLevelView? original)
    {
        InitializeComponent();
        _original = original;
        TitleText.Text = original is null ? "新增品牌会员等级" : $"编辑品牌会员等级：{original.DisplayName}";
        if (original is not null)
        {
            LevelCodeBox.Text = original.LevelCode;
            DisplayNameBox.Text = original.DisplayName;
            SortOrderBox.Text = original.SortOrder.ToString(CultureInfo.InvariantCulture);
            EnabledBox.IsChecked = original.Enabled;
        }
    }

    public UpsertMemberLevelRequest Request => new(
        LevelCodeBox.Text.Trim().ToUpperInvariant(),
        DisplayNameBox.Text.Trim(),
        int.TryParse(SortOrderBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sort) ? sort : 0,
        EnabledBox.IsChecked == true);

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LevelCodeBox.Text) || string.IsNullOrWhiteSpace(DisplayNameBox.Text))
        {
            ErrorText.Text = "等级编码和名称不能为空。";
            return;
        }

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
