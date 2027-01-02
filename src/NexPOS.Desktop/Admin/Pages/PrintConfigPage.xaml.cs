using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Desktop.Pos;

namespace NexPOS.Desktop.Admin.Pages;

public partial class PrintConfigPage : UserControl, IAdminPage
{
    private readonly StoreConfigService _storeConfig;
    private readonly ReceiptPrintCoordinator _receiptPrint;
    private readonly CurrentUserSession _session;
    private string? _savedSnapshot;
    private bool _loading;
    private bool _isSaving;

    public PrintConfigPage(StoreConfigService storeConfig, ReceiptPrintCoordinator receiptPrint, CurrentUserSession session)
    {
        InitializeComponent();
        _storeConfig = storeConfig;
        _receiptPrint = receiptPrint;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysPrintConfig;
    public bool HasUnsavedChanges => !_loading && _savedSnapshot is not null && !string.Equals(CaptureFormSnapshot(), _savedSnapshot, StringComparison.Ordinal);
    public string UnsavedChangesMessage => "小票打印配置有未保存修改，确定离开吗？";
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            StoreSettingsView settings;
            using (_session.BeginAdminScope())
            {
                settings = await _storeConfig.GetStoreSettingsAsync();
            }

            var p = settings.Print;
            AutoPrintCheck.IsChecked = p.AutoPrint;
            OpenDrawerCheck.IsChecked = p.OpenCashDrawer;
            FeedLinesBox.Text = p.FeedLines.ToString();
            HeaderBox.Text = p.Header;
            WelcomeBox.Text = p.WelcomeText ?? string.Empty;
            PhoneBox.Text = p.Phone ?? string.Empty;
            AddressBox.Text = p.Address ?? string.Empty;
            FooterBox.Text = p.FooterText ?? string.Empty;
            _savedSnapshot = CaptureFormSnapshot();
            UpdatePreview();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载小票打印配置失败：{ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        if (!int.TryParse(FeedLinesBox.Text.Trim(), out var feedLines) || feedLines is < 0 or > 10)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "切纸前走纸行数必须为 0 到 10 之间的整数。");
            return;
        }

        _isSaving = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _storeConfig.UpdatePrintConfigAsync(new UpdatePrintConfigRequest(
                    HeaderBox.Text.Trim(),
                    PhoneBox.Text.Trim(),
                    AddressBox.Text.Trim(),
                    WelcomeBox.Text.Trim(),
                    FooterBox.Text.Trim(),
                    AutoPrintCheck.IsChecked == true,
                    OpenDrawerCheck.IsChecked == true,
                    feedLines));
            }

            _savedSnapshot = CaptureFormSnapshot();
            FeedbackBar.Show(FeedbackLevel.Success, "小票打印与硬件设置已保存生效。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存打印配置失败：{ex.Message}");
        }
        finally
        {
            _isSaving = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private async void OnTestPrintClick(object sender, RoutedEventArgs e)
    {
        var orderNo = TestOrderNoBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先输入一个真实存在的订单号再执行测试打印。");
            return;
        }

        try
        {
            bool sent;
            using (_session.BeginAdminScope())
            {
                sent = await _receiptPrint.ReprintAsync(orderNo);
            }

            FeedbackBar.Show(sent ? FeedbackLevel.Success : FeedbackLevel.Warning,
                sent ? $"订单 {orderNo} 测试小票已发送至默认打印机。" : $"未能发送打印：请确认订单号 {orderNo} 存在且已安装默认热敏打印机。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"测试打印失败：{ex.Message}");
        }
    }

    private async void OnTestDrawerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var ok = await _receiptPrint.OpenCashDrawerAsync();
            FeedbackBar.Show(ok ? FeedbackLevel.Success : FeedbackLevel.Warning,
                ok ? "开钱箱指令已发送至默认打印机。" : "未检测到可用默认打印机，跳过开钱箱测试。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"开钱箱测试失败：{ex.Message}");
        }
        finally
        {
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private string CaptureFormSnapshot()
        => string.Join("\u001F",
            AutoPrintCheck.IsChecked == true ? "1" : "0",
            OpenDrawerCheck.IsChecked == true ? "1" : "0",
            FeedLinesBox.Text,
            HeaderBox.Text,
            WelcomeBox.Text,
            PhoneBox.Text,
            AddressBox.Text,
            FooterBox.Text);

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePreview();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
    }

    private void UpdatePreview()
    {
        if (PreviewHeaderText is null || HeaderBox is null || WelcomeBox is null ||
            PhoneBox is null || AddressBox is null || FooterBox is null)
        {
            return;
        }

        PreviewHeaderText.Text = string.IsNullOrWhiteSpace(HeaderBox.Text) ? "未设置店铺名称" : HeaderBox.Text.Trim();
        PreviewWelcomeText.Text = WelcomeBox.Text.Trim();
        PreviewWelcomeText.Visibility = string.IsNullOrWhiteSpace(WelcomeBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        PreviewPhoneText.Text = $"门店热线: {PhoneBox.Text.Trim()}";
        PreviewPhoneText.Visibility = string.IsNullOrWhiteSpace(PhoneBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        PreviewAddressText.Text = $"门店地址: {AddressBox.Text.Trim()}";
        PreviewAddressText.Visibility = string.IsNullOrWhiteSpace(AddressBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        PreviewFooterText.Text = FooterBox.Text.Trim();
        PreviewFooterText.Visibility = string.IsNullOrWhiteSpace(FooterBox.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
