using System.Windows;
using WanxiangPOS.Application.System;
using WanxiangPOS.Domain.Shared;
using WanxiangPOS.Domain.System;

namespace WanxiangPOS.Desktop;

public partial class StoreConfigWindow : Window
{
    private readonly StoreConfigService _storeConfigService;
    private readonly CustomerDisplayConfigService _displayConfigService;
    private readonly CurrentUserSession _currentUser;

    public StoreConfigWindow(
        StoreConfigService storeConfigService,
        CustomerDisplayConfigService displayConfigService,
        CurrentUserSession currentUser)
    {
        InitializeComponent();
        _storeConfigService = storeConfigService;
        _displayConfigService = displayConfigService;
        _currentUser = currentUser;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        StatusText.Text = string.Empty;
        var canEdit = _currentUser.HasPermission(PermissionCatalog.StoreEdit);
        SaveStoreButton.IsEnabled = canEdit;
        SavePrintButton.IsEnabled = canEdit;
        SaveDisplayButton.IsEnabled = canEdit;
        SaveStrategyButton.IsEnabled = canEdit;
        AddBrandButton.IsEnabled = canEdit;
        UpdateBrandButton.IsEnabled = canEdit;
        DeleteBrandButton.IsEnabled = canEdit;

        try
        {
            var settings = await _storeConfigService.GetStoreSettingsAsync();
            StoreCodeText.Text = settings.Store.StoreCode;
            StoreNameBox.Text = settings.Store.StoreName;
            ContactPhoneBox.Text = settings.Store.ContactPhone ?? string.Empty;
            AddressBox.Text = settings.Store.Address ?? string.Empty;
            LogoPathBox.Text = settings.Store.LogoPath ?? string.Empty;
            IconPathBox.Text = settings.Store.IconPath ?? string.Empty;
            RemarkBox.Text = settings.Store.Remark ?? string.Empty;

            PrintHeaderBox.Text = settings.Print.Header;
            PrintPhoneBox.Text = settings.Print.Phone ?? string.Empty;
            PrintAddressBox.Text = settings.Print.Address ?? string.Empty;
            WelcomeTextBox.Text = settings.Print.WelcomeText ?? string.Empty;
            FooterTextBox.Text = settings.Print.FooterText ?? string.Empty;
            AutoPrintCheck.IsChecked = settings.Print.AutoPrint;
            OpenDrawerCheck.IsChecked = settings.Print.OpenCashDrawer;

            // D-027 #6：客显配置四项
            var display = await _displayConfigService.GetAsync();
            DisplayWelcomeBox.Text = display.WelcomeText;
            DisplayPromoThresholdBox.Text = display.PromoThreshold;
            DisplayPromoTemplateBox.Text = display.PromoTemplate;
            DisplayPaymentCodesBox.Text = display.PaymentCodes;

            LowStockCheck.IsChecked = settings.Strategy.LowStockAlertEnabled;
            BackupTimeBox.Text = settings.Strategy.DailyBackupTime;
            SnapshotMinutesBox.Text = settings.Strategy.SnapshotRefreshMinutes.ToString();
            CloudSyncCheck.IsChecked = settings.Strategy.CloudSyncEnabled;

            BrandsGrid.ItemsSource = settings.Brands;
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private async void OnSaveStoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _storeConfigService.UpdateStoreInfoAsync(new UpdateStoreInfoRequest(
                StoreNameBox.Text,
                LogoPathBox.Text,
                IconPathBox.Text,
                RemarkBox.Text,
                ContactPhoneBox.Text,
                AddressBox.Text));
            await LoadAsync();
            StatusText.Text = "门店基础信息已保存。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private async void OnSavePrintClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _storeConfigService.UpdatePrintConfigAsync(new UpdatePrintConfigRequest(
                PrintHeaderBox.Text,
                PrintPhoneBox.Text,
                PrintAddressBox.Text,
                WelcomeTextBox.Text,
                FooterTextBox.Text,
                AutoPrintCheck.IsChecked == true,
                OpenDrawerCheck.IsChecked == true));
            await LoadAsync();
            StatusText.Text = "小票打印配置已保存。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private async void OnSaveDisplayClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _displayConfigService.UpdateAsync(new UpdateCustomerDisplayConfigRequest(
                DisplayWelcomeBox.Text,
                DisplayPromoThresholdBox.Text,
                DisplayPromoTemplateBox.Text.Replace("\r", string.Empty).Replace("\n", "|"),
                DisplayPaymentCodesBox.Text));
            await LoadAsync();
            StatusText.Text = "客显配置已保存。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private async void OnSaveStrategyClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SnapshotMinutesBox.Text.Trim(), out var minutes))
        {
            StatusText.Text = "快照刷新间隔必须是整数。";
            return;
        }

        try
        {
            await _storeConfigService.UpdateBusinessStrategyAsync(new UpdateBusinessStrategyRequest(
                LowStockCheck.IsChecked == true,
                BackupTimeBox.Text.Trim(),
                minutes,
                CloudSyncCheck.IsChecked == true));
            await LoadAsync();
            StatusText.Text = "经营策略已保存。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private UpsertBrandConfigRequest ReadBrandRequest()
        => new(BrandCodeBox.Text.Trim(), BrandNameBox.Text.Trim(), BrandCouponCheck.IsChecked == true);

    private async void OnAddBrandClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _storeConfigService.AddBrandConfigAsync(ReadBrandRequest());
            await LoadAsync();
            StatusText.Text = "品牌策略已新增。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"新增失败：{ex.Message}";
        }
    }

    private async void OnUpdateBrandClick(object sender, RoutedEventArgs e)
    {
        if (BrandsGrid.SelectedItem is not BrandConfigView brand)
        {
            StatusText.Text = "请先选择品牌配置。";
            return;
        }

        try
        {
            await _storeConfigService.UpdateBrandConfigAsync(brand.Id, ReadBrandRequest());
            await LoadAsync();
            StatusText.Text = "品牌策略已更新。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"更新失败：{ex.Message}";
        }
    }

    private async void OnDeleteBrandClick(object sender, RoutedEventArgs e)
    {
        if (BrandsGrid.SelectedItem is not BrandConfigView brand)
        {
            StatusText.Text = "请先选择品牌配置。";
            return;
        }

        try
        {
            await _storeConfigService.RemoveBrandConfigAsync(brand.Id);
            await LoadAsync();
            StatusText.Text = "品牌策略已删除。";
        }
        catch (BusinessException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"删除失败：{ex.Message}";
        }
    }
}
