using System.Globalization;
using System.Windows;
using NexPOS.Application.Marketing;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Marketing;

public partial class CouponRuleEditorWindow : Window
{
    private readonly MarketingCouponService _marketingService;
    private readonly CurrentUserSession _session;
    private readonly CouponRuleSummaryDto? _existing;

    public CouponRuleEditorWindow(
        MarketingCouponService marketingService,
        CurrentUserSession session,
        CouponRuleSummaryDto? existing = null)
    {
        InitializeComponent();
        _marketingService = marketingService;
        _session = session;
        _existing = existing;
        Title = existing is null ? "新增满减券规则" : "编辑满减券规则";

        if (existing is not null)
        {
            NameBox.Text = existing.Name;
            ThresholdBox.Text = existing.ThresholdAmount.ToString("0.00", CultureInfo.InvariantCulture);
            DiscountBox.Text = existing.DiscountAmount.ToString("0.00", CultureInfo.InvariantCulture);
            ValidDaysBox.Text = existing.ValidDays.ToString(CultureInfo.InvariantCulture);
            EnabledCheck.IsChecked = existing.Enabled;
            RemarkBox.Text = existing.Remark ?? string.Empty;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = string.Empty;
        if (!decimal.TryParse(ThresholdBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var threshold) || threshold <= 0m)
        {
            ErrorText.Text = "请输入大于 0 的使用门槛金额。";
            return;
        }

        if (!decimal.TryParse(DiscountBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var discount) || discount <= 0m)
        {
            ErrorText.Text = "请输入大于 0 的减免金额。";
            return;
        }

        int.TryParse(ValidDaysBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var validDays);

        SaveButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _marketingService.SaveCouponRuleAsync(new SaveCouponRuleRequest(
                    _existing?.Id,
                    NameBox.Text.Trim(),
                    threshold,
                    discount,
                    Math.Max(0, validDays),
                    EnabledCheck.IsChecked == true,
                    RemarkBox.Text.Trim()));
            }

            DialogResult = true;
        }
        catch (BusinessException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"保存失败：{ex.Message}";
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }
}
