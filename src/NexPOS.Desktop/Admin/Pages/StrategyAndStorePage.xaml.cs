using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.Shared;

namespace NexPOS.Desktop.Admin.Pages;

public partial class StrategyAndStorePage : UserControl, IAdminPage
{
    private readonly StoreConfigService _storeConfig;
    private readonly CurrentUserSession _session;
    private StoreProfileView? _loadedProfile;
    private bool _loadedCloudSyncEnabled;
    private string? _savedSnapshot;
    private bool _loading;
    private bool _isSaving;

    public StrategyAndStorePage(StoreConfigService storeConfig, CurrentUserSession session)
    {
        InitializeComponent();
        _storeConfig = storeConfig;
        _session = session;
        Loaded += async (_, _) => await LoadAsync();
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysStrategy;
    public bool HasUnsavedChanges => !_loading && _savedSnapshot is not null && !string.Equals(CaptureFormSnapshot(), _savedSnapshot, StringComparison.Ordinal);
    public string UnsavedChangesMessage => "经营策略与门店配置有未保存修改，确定离开吗？";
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

            _loadedProfile = settings.Store;
            StoreNameBox.Text = settings.Store.StoreName;
            StoreCodeBox.Text = settings.Store.StoreCode;
            ContactPhoneBox.Text = settings.Store.ContactPhone ?? string.Empty;
            AddressBox.Text = settings.Store.Address ?? string.Empty;
            RemarkBox.Text = settings.Store.Remark ?? string.Empty;

            var s = settings.Strategy;
            TrafficOrderBox.Text = s.TrafficOrderThreshold.ToString("0.##", CultureInfo.InvariantCulture);
            TrafficValueBox.Text = s.TrafficValueThreshold.ToString("0.##", CultureInfo.InvariantCulture);
            LeadTimeBox.Text = s.TurnoverLeadTime.ToString(CultureInfo.InvariantCulture);
            TargetDaysBox.Text = s.TurnoverTargetDays.ToString(CultureInfo.InvariantCulture);
            DeadStockBox.Text = s.DeadStockDays.ToString(CultureInfo.InvariantCulture);
            WeeklyDaysBox.Text = s.WeeklyAnalysisDays.ToString(CultureInfo.InvariantCulture);
            MonthlyDaysBox.Text = s.MonthlyAnalysisDays.ToString(CultureInfo.InvariantCulture);

            DailyBackupTimeBox.Text = s.DailyBackupTime;
            SnapshotRefreshBox.Text = s.SnapshotRefreshMinutes.ToString(CultureInfo.InvariantCulture);
            LowStockAlertCheck.IsChecked = s.LowStockAlertEnabled;
            _loadedCloudSyncEnabled = s.CloudSyncEnabled;
            _savedSnapshot = CaptureFormSnapshot();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"加载经营策略失败：{ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnSaveAllClick(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        if (!decimal.TryParse(TrafficOrderBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var tOrder) ||
            !decimal.TryParse(TrafficValueBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var tValue) ||
            !int.TryParse(LeadTimeBox.Text.Trim(), out var lead) ||
            !int.TryParse(TargetDaysBox.Text.Trim(), out var target) ||
            !int.TryParse(DeadStockBox.Text.Trim(), out var dead) ||
            !int.TryParse(WeeklyDaysBox.Text.Trim(), out var wDays) ||
            !int.TryParse(MonthlyDaysBox.Text.Trim(), out var mDays) ||
            !int.TryParse(SnapshotRefreshBox.Text.Trim(), out var refreshMin))
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请检查数值型参数格式是否正确（不能包含非数字字符）。");
            return;
        }

        _isSaving = true;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _storeConfig.UpdateStoreInfoAsync(new UpdateStoreInfoRequest(
                    StoreNameBox.Text.Trim(),
                    _loadedProfile?.LogoPath,
                    _loadedProfile?.IconPath,
                    RemarkBox.Text.Trim(),
                    ContactPhoneBox.Text.Trim(),
                    AddressBox.Text.Trim()));

                await _storeConfig.UpdateBusinessStrategyAsync(new UpdateBusinessStrategyRequest(
                    LowStockAlertCheck.IsChecked == true,
                    DailyBackupTimeBox.Text.Trim(),
                    refreshMin,
                    _loadedCloudSyncEnabled,
                    tOrder,
                    tValue,
                    lead,
                    target,
                    dead,
                    wDays,
                    mDays));
            }

            _savedSnapshot = CaptureFormSnapshot();
            FeedbackBar.Show(FeedbackLevel.Success, "经营策略与门店基础配置已全部保存生效。");
        }
        catch (BusinessException ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, ex.Message);
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存配置失败：{ex.Message}");
        }
        finally
        {
            _isSaving = false;
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private string CaptureFormSnapshot()
        => string.Join("\u001F",
            StoreNameBox.Text,
            ContactPhoneBox.Text,
            AddressBox.Text,
            RemarkBox.Text,
            TrafficOrderBox.Text,
            TrafficValueBox.Text,
            LeadTimeBox.Text,
            TargetDaysBox.Text,
            DeadStockBox.Text,
            WeeklyDaysBox.Text,
            MonthlyDaysBox.Text,
            DailyBackupTimeBox.Text,
            SnapshotRefreshBox.Text,
            LowStockAlertCheck.IsChecked == true ? "1" : "0");

    private void OnFieldChanged(object sender, TextChangedEventArgs e) { }
    private void OnOptionChanged(object sender, RoutedEventArgs e) { }
}
