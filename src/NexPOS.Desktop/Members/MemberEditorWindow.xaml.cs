using System.Text.RegularExpressions;
using System.Windows;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class MemberEditorWindow : Window
{
    private static readonly Regex PhoneRegex = new("^1[3-9]\\d{9}$", RegexOptions.Compiled);

    private readonly MemberView? _member;
    private readonly MemberCatalogView _catalog;

    public MemberEditorWindow(MemberView? member, MemberCatalogView catalog)
    {
        InitializeComponent();
        _member = member;
        _catalog = catalog;
        BuildBrandLevelRows();

        if (member is not null)
        {
            NameBox.Text = member.Name;
            PhoneBox.Text = member.Phone;
            RemarkBox.Text = member.Remark;
        }
    }

    public MemberUpsertRequest? Request { get; private set; }

    private void BuildBrandLevelRows()
    {
        var names = _catalog.Levels
            .Where(x => x.Enabled)
            .Select(x => x.DisplayName)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (_member is not null)
        {
            names.AddRange(_member.BrandLevelDesc.Values);
            names = names.Distinct(StringComparer.Ordinal).ToList();
        }

        var options = new List<string> { MemberUiText.NoLevelSelection };
        options.AddRange(names);

        var rows = _catalog.Brands.Select(brand =>
        {
            var code = _member is not null && _member.BrandLevels.TryGetValue(brand.Id, out var existing)
                ? existing
                : null;
            var display = code is not null && _member is not null &&
                          _member.BrandLevelDesc.TryGetValue(brand.Name, out var label)
                ? label
                : null;

            return new MemberBrandLevelEditRow
            {
                BrandId = brand.Id,
                BrandName = brand.Name,
                LevelOptions = options,
                SelectedLevel = display ?? MemberUiText.NoLevelSelection
            };
        }).ToList();

        BrandLevelsItems.ItemsSource = rows;
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var phone = PhoneBox.Text.Trim();
        if (name.Length == 0 || name.Length > 24)
        {
            StatusText.Text = "会员名称不能为空且不得超过 24 个字符。";
            return;
        }

        if (!PhoneRegex.IsMatch(phone))
        {
            StatusText.Text = MemberUiText.PhonePatternMessage;
            return;
        }

        var brandLevels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in (IEnumerable<MemberBrandLevelEditRow>)BrandLevelsItems.ItemsSource)
        {
            if (string.IsNullOrWhiteSpace(row.SelectedLevel) ||
                string.Equals(row.SelectedLevel, MemberUiText.NoLevelSelection, StringComparison.Ordinal))
            {
                continue;
            }

            var level = _catalog.Levels.FirstOrDefault(x =>
                string.Equals(x.DisplayName, row.SelectedLevel, StringComparison.Ordinal));
            if (level is not null)
            {
                brandLevels[row.BrandId] = level.Code;
            }
        }

        Request = new MemberUpsertRequest(
            _member?.Id,
            name,
            "MEMBER",
            phone,
            _member?.Province ?? string.Empty,
            _member?.City ?? string.Empty,
            _member?.District ?? string.Empty,
            _member?.Address ?? string.Empty,
            Coupon: 0m,
            RemarkBox.Text,
            brandLevels);

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private sealed class MemberBrandLevelEditRow
    {
        public string BrandId { get; init; } = string.Empty;
        public string BrandName { get; init; } = string.Empty;
        public IReadOnlyList<string> LevelOptions { get; init; } = Array.Empty<string>();
        public string? SelectedLevel { get; set; }
    }
}
