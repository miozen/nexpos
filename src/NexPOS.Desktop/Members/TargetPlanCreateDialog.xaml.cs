using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexPOS.Application.Members;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Members;

/// <summary>
/// 1:1 对齐 V1.0.14 TargetBenefitPanel.vue「建立会员升级计划」3 字段弹窗：
/// 升级目标（已启用的 TARGET 档位下拉）+ 初始进度（0 ~ 目标金额）+ 原因（可选备注）。
/// </summary>
public partial class TargetPlanCreateDialog : Window
{
    private sealed record TierOption(BrandBenefitTierDto Tier)
    {
        public string DisplayText => $"{Tier.BrandName} / {Tier.Name} / 目标 ¥{Tier.TargetAmount:N2}";
    }

    public BrandBenefitTierDto? SelectedTier => (TierCombo.SelectedItem as TierOption)?.Tier;
    public decimal InitialProgress { get; private set; }
    public string Reason => ReasonBox.Text.Trim();

    public TargetPlanCreateDialog(IReadOnlyList<BrandBenefitTierDto> enabledTargetTiers)
    {
        InitializeComponent();
        TierCombo.ItemsSource = enabledTargetTiers.Select(t => new TierOption(t)).ToList();
        if (enabledTargetTiers.Count > 0)
        {
            TierCombo.SelectedIndex = 0;
        }
        UpdateState();
    }

    private void OnTierSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void UpdateState()
    {
        ConfirmButton.IsEnabled = SelectedTier is not null;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (SelectedTier is not { } tier)
        {
            ShowError("请选择升级目标档位。");
            return;
        }

        if (!decimal.TryParse(InitialProgressBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var initVal) || initVal < 0m)
        {
            ShowError("初始进度必须为不小于 0 的数字。");
            return;
        }

        initVal = PosMath.RoundHalfUp(initVal);
        if (initVal > tier.TargetAmount)
        {
            ShowError($"初始进度不得超过目标金额（¥{tier.TargetAmount:N2}）。");
            return;
        }

        if (string.IsNullOrWhiteSpace(tier.UpgradeLevelCode))
        {
            ShowError("该升级档位未配置达标等级，请先在「品牌权益档位」中完善配置。");
            return;
        }

        InitialProgress = initVal;
        DialogResult = true;
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
