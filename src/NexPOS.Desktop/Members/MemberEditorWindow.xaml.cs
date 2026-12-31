using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using NexPOS.Application.Members;

namespace NexPOS.Desktop.Members;

public partial class MemberEditorWindow : Window
{
    private static readonly Regex PhoneRegex = new("^1[3-9]\\d{9}$", RegexOptions.Compiled);
    private const string NoOpenLevelsLabel = "（未开放等级）";

    private readonly MemberView? _member;
    private readonly MemberCatalogView _catalog;

    public MemberEditorWindow(MemberView? member, MemberCatalogView catalog)
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; } };
        _member = member;
        _catalog = catalog;
        Title = member is null ? "新增会员" : $"编辑会员：{member.Name}";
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
        if (_catalog.Brands.Count == 0)
        {
            EmptyBrandsHint.Visibility = Visibility.Visible;
            BrandLevelsItems.ItemsSource = Array.Empty<MemberBrandLevelEditRow>();
            return;
        }

        EmptyBrandsHint.Visibility = Visibility.Collapsed;
        var enabledLevels = _catalog.Levels.Where(x => x.Enabled).ToList();

        var rows = _catalog.Brands.Select(brand =>
        {
            var existingCode = _member is not null && _member.BrandLevels.TryGetValue(brand.Id, out var code)
                ? code
                : null;
            var existingDisplay = existingCode is not null && _member is not null &&
                                  _member.BrandLevelDesc.TryGetValue(brand.Name, out var label)
                ? label
                : null;

            // 按该品牌开放的启用会员等级过滤；若未传 OpenLevelCodes 则回退全部启用等级
            var allowedLevels = brand.OpenLevelCodes is null
                ? enabledLevels
                : enabledLevels
                    .Where(l => brand.OpenLevelCodes.Contains(l.Code, StringComparer.OrdinalIgnoreCase))
                    .ToList();

            var optionNames = allowedLevels
                .Select(x => x.DisplayName)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (string.IsNullOrWhiteSpace(existingDisplay) && !string.IsNullOrWhiteSpace(existingCode))
            {
                // DEF-014: 历史等级码不在当前字典/开放列表时以保留标签呈现，避免编辑保存时回退空选项误删
                existingDisplay = $"{existingCode}（历史保留）";
            }

            if (!string.IsNullOrWhiteSpace(existingDisplay) && !optionNames.Contains(existingDisplay, StringComparer.Ordinal))
            {
                optionNames.Add(existingDisplay);
            }

            if (optionNames.Count == 0)
            {
                return new MemberBrandLevelEditRow
                {
                    BrandId = brand.Id,
                    BrandName = brand.Name,
                    OriginalCode = existingCode,
                    LevelOptions = [NoOpenLevelsLabel],
                    SelectedLevel = NoOpenLevelsLabel,
                    HasOptions = false,
                    HintToolTip = $"品牌「{brand.Name}」暂未配置开放会员等级，请在「商品管理 → 品牌」中配置。"
                };
            }

            var options = new List<string> { MemberUiText.NoLevelSelection };
            options.AddRange(optionNames);

            return new MemberBrandLevelEditRow
            {
                BrandId = brand.Id,
                BrandName = brand.Name,
                OriginalCode = existingCode,
                LevelOptions = options,
                SelectedLevel = existingDisplay ?? MemberUiText.NoLevelSelection,
                HasOptions = true,
                HintToolTip = $"选择该会员在「{brand.Name}」品牌下的专属等级"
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
            if (!row.HasOptions || string.Equals(row.SelectedLevel, NoOpenLevelsLabel, StringComparison.Ordinal))
            {
                // DEF-014: 品牌暂未开放等级时保留会员原有的历史等级码，不静默清空
                if (!string.IsNullOrWhiteSpace(row.OriginalCode))
                {
                    brandLevels[row.BrandId] = row.OriginalCode;
                }
                continue;
            }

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
            else if (!string.IsNullOrWhiteSpace(row.OriginalCode))
            {
                // DEF-014: 字典外历史等级码原样保留
                brandLevels[row.BrandId] = row.OriginalCode;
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
            Coupon: _member?.Coupon ?? 0m,
            RemarkBox.Text.Trim(),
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
        public string? OriginalCode { get; init; }
        public IReadOnlyList<string> LevelOptions { get; init; } = Array.Empty<string>();
        public string? SelectedLevel { get; set; }
        public bool HasOptions { get; init; } = true;
        public string? HintToolTip { get; init; }
    }
}
