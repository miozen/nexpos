using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class CustomerDisplayConfigPage : UserControl, IAdminPage
{
    private readonly CustomerDisplayConfigService _service;
    private readonly CurrentUserSession _session;
    private bool _dirty;
    private bool _loading;

    public CustomerDisplayConfigPage(CustomerDisplayConfigService service, CurrentUserSession session)
    {
        InitializeComponent();
        _service = service;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysCustomerDisplay;
    public bool HasUnsavedChanges => _dirty;
    public string UnsavedChangesMessage => "客显副屏配置有未保存修改，确定离开吗？";
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            CustomerDisplayConfigView view;
            using (_session.BeginAdminScope())
            {
                view = await _service.GetAsync();
            }

            WelcomeTextBox.Text = view.WelcomeText;
            PromoThresholdBox.Text = view.PromoThreshold;
            PromoTemplateBox.Text = view.PromoTemplate;
            PaymentCodesBox.Text = view.PaymentCodes;
            _dirty = false;
            UpdatePreview();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载客显配置失败：{ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                await _service.UpdateAsync(new UpdateCustomerDisplayConfigRequest(
                    WelcomeTextBox.Text.Trim(),
                    PromoThresholdBox.Text.Trim(),
                    PromoTemplateBox.Text.Trim(),
                    PaymentCodesBox.Text.Trim()));
            }

            _dirty = false;
            FeedbackBar.Show(FeedbackLevel.Success, "客显副屏配置已保存生效。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存客显配置失败：{ex.Message}");
        }
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) _dirty = true;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        PreviewWelcomeText.Text = string.IsNullOrWhiteSpace(WelcomeTextBox.Text) ? "欢迎光临！" : WelcomeTextBox.Text.Trim();
        var tpl = string.IsNullOrWhiteSpace(PromoTemplateBox.Text) ? "满 {threshold} 享优惠，再买 {diff} 元即可立减！" : PromoTemplateBox.Text.Trim();
        var firstThreshold = PromoThresholdBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "99";
        PreviewPromoText.Text = tpl.Replace("{threshold}", firstThreshold).Replace("{diff}", "15.00");
        var codes = string.IsNullOrWhiteSpace(PaymentCodesBox.Text) ? "微信支付 / 支付宝" : PaymentCodesBox.Text.Trim();
        PreviewPayCodesText.Text = $"已配置收款渠道：{codes}";
    }

    private void OnPreviewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        var soft = (Style)FindResource("SoftPrimaryButton");
        var outline = (Style)FindResource("OutlineButton");
        BtnIdle.Style = mode == "idle" ? soft : outline;
        BtnCart.Style = mode == "cart" ? soft : outline;
        BtnPay.Style = mode == "pay" ? soft : outline;

        IdlePreviewPanel.Visibility = mode == "idle" ? Visibility.Visible : Visibility.Collapsed;
        CartPreviewPanel.Visibility = mode == "cart" ? Visibility.Visible : Visibility.Collapsed;
        PayPreviewPanel.Visibility = mode == "pay" ? Visibility.Visible : Visibility.Collapsed;
    }
}
