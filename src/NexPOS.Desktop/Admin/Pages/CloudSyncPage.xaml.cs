using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexPOS.Application.CloudSync;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;
using NexPOS.Domain.System;

namespace NexPOS.Desktop.Admin.Pages;

/// <summary>
/// R3.10 NexPos云同步工作区（双 Tab：同步设置 + 分页同步日志；统一星云蓝紫 UI 契约与 D-039）。
/// </summary>
public partial class CloudSyncPage : UserControl, IAdminPage
{
    private readonly MemberCloudSyncService _cloudSyncService;
    private readonly CurrentUserSession _session;

    private bool _ready;
    private bool _suppressDirty;
    private bool _signingSecretVisible;
    private bool _searchSecretVisible;
    private string? _savedSnapshot;
    private string? _revealedSigningSecret;
    private string? _revealedSearchSecret;
    private int _currentPage = 1;
    private int _pageSize = 50;
    private MemberCloudSyncConfigView? _lastConfig;
    private MemberCloudSyncStatusView? _lastStatus;

    public string PageKey => AdminMenuTreeBuilder.KeySysCloudSync;
    public bool HasUnsavedChanges => _ready && !_suppressDirty && _savedSnapshot is not null && !string.Equals(CaptureFormSnapshot(), _savedSnapshot, StringComparison.Ordinal);
    public string UnsavedChangesMessage => "NexPos云同步设置尚未保存，确认放弃修改并离开当前页面吗？";

    public CloudSyncPage(MemberCloudSyncService cloudSyncService, CurrentUserSession session)
    {
        InitializeComponent();
        _cloudSyncService = cloudSyncService;
        _session = session;
        LogKeywordBox.SearchSubmitted += () => { _currentPage = 1; _ = ReloadLogsOnlyAsync(); };
        LogKeywordBox.Cleared += () => { _currentPage = 1; _ = ReloadLogsOnlyAsync(); };
        LogPager.PageChanged += OnLogPageChanged;
        LogStateOverlay.RetryRequested += () => _ = ReloadLogsOnlyAsync();
        _ready = true;
        Loaded += OnLoaded;
    }

    public void SaveState(AdminWorkspaceStateStore store)
    {
    }

    public void DisposePage()
    {
        Loaded -= OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await ReloadAllAsync();
    }

    private async Task ReloadAllAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var config = await _cloudSyncService.GetConfigAsync();
                var status = await _cloudSyncService.GetStatusAsync();
                ApplyConfigToForm(config);
                ApplyStatus(status);
            }

            await ReloadLogsOnlyAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取NexPos云同步设置失败：{ex.Message}");
        }
    }

    private async Task ReloadStatusAndLogsAsync()
    {
        try
        {
            using (_session.BeginAdminScope())
            {
                var status = await _cloudSyncService.GetStatusAsync();
                ApplyStatus(status);
            }

            await ReloadLogsOnlyAsync();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取NexPos云同步状态失败：{ex.Message}");
        }
    }

    private async Task ReloadLogsOnlyAsync()
    {
        if (_cloudSyncService is null) return;
        try
        {
            MemberCloudSyncLogPageView page;
            using (_session.BeginAdminScope())
            {
                page = await _cloudSyncService.QuerySyncLogsAsync(
                    keyword: LogKeywordBox.Text.Trim(),
                    statusFilter: GetSelectedStatusFilter(),
                    page: _currentPage,
                    pageSize: _pageSize);
            }

            SyncLogGrid.ItemsSource = page.Items;
            LogPager.Update(page.TotalCount, page.Page, page.PageSize);
            if (page.TotalCount == 0)
            {
                LogStateOverlay.ShowEmpty("暂无同步日志", "尚未产生同步记录，或当前筛选条件下无匹配结果。");
            }
            else
            {
                LogStateOverlay.Hide();
            }
        }
        catch (Exception ex)
        {
            LogStateOverlay.ShowError("同步日志加载失败", ex.Message);
            FeedbackBar.Show(FeedbackLevel.Error, $"读取同步日志失败：{ex.Message}");
        }
    }

    private string? GetSelectedStatusFilter()
    {
        if (LogStatusFilterCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
        {
            return tag;
        }

        return null;
    }

    private void ApplyConfigToForm(MemberCloudSyncConfigView config)
    {
        _lastConfig = config;
        _suppressDirty = true;
        try
        {
            EndpointBox.Text = config.Endpoint ?? string.Empty;
            StoreIdBox.Text = string.IsNullOrWhiteSpace(config.StoreId) ? "store-01" : config.StoreId;
            EnabledCheckBox.IsChecked = config.Enabled;

            _signingSecretVisible = false;
            _searchSecretVisible = false;
            _revealedSigningSecret = null;
            _revealedSearchSecret = null;
            SigningSecretPasswordBox.Password = string.Empty;
            SigningSecretTextBox.Text = string.Empty;
            SigningSecretPasswordBox.Visibility = Visibility.Visible;
            SigningSecretTextBox.Visibility = Visibility.Collapsed;
            ToggleSigningSecretButton.Content = "显示";

            SearchSecretPasswordBox.Password = string.Empty;
            SearchSecretTextBox.Text = string.Empty;
            SearchSecretPasswordBox.Visibility = Visibility.Visible;
            SearchSecretTextBox.Visibility = Visibility.Collapsed;
            ToggleSearchSecretButton.Content = "显示";

            SigningSecretHintText.Text = config.SigningSecretConfigured
                ? "已设置；留空则保持不变，点击「显示」可查看已保存密钥"
                : "请输入同步密钥（Base64）";
            SearchSecretHintText.Text = config.SearchHmacSecretConfigured
                ? "已设置；留空则保持不变，点击「显示」可查看已保存密钥"
                : "请输入会员检索密钥（Base64）";

            var canManage = CanManage();
            EndpointBox.IsReadOnly = !canManage;
            StoreIdBox.IsReadOnly = !canManage;
            SigningSecretPasswordBox.IsEnabled = canManage;
            SigningSecretTextBox.IsReadOnly = !canManage;
            SearchSecretPasswordBox.IsEnabled = canManage;
            SearchSecretTextBox.IsReadOnly = !canManage;
            EnabledCheckBox.IsEnabled = canManage;
            SaveButton.IsEnabled = canManage;
            ToggleSigningSecretButton.IsEnabled = canManage;
            ToggleSearchSecretButton.IsEnabled = canManage;
        }
        finally
        {
            _savedSnapshot = CaptureFormSnapshot();
            _suppressDirty = false;
        }
    }

    private string CaptureFormSnapshot()
    {
        var signingDirty = _signingSecretVisible
            ? !string.Equals(SigningSecretTextBox.Text, _revealedSigningSecret ?? string.Empty, StringComparison.Ordinal)
            : !string.IsNullOrEmpty(SigningSecretPasswordBox.Password);
        var searchDirty = _searchSecretVisible
            ? !string.Equals(SearchSecretTextBox.Text, _revealedSearchSecret ?? string.Empty, StringComparison.Ordinal)
            : !string.IsNullOrEmpty(SearchSecretPasswordBox.Password);

        return string.Join("\u001F",
            EndpointBox.Text,
            StoreIdBox.Text,
            EnabledCheckBox.IsChecked == true ? "1" : "0",
            signingDirty ? "1" : "0",
            searchDirty ? "1" : "0");
    }

    private void ApplyStatus(MemberCloudSyncStatusView status)
    {
        _lastStatus = status;
        var canManage = CanManage();

        if (status.Enabled && !status.ConfigurationComplete)
        {
            StatusAlertBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
            StatusAlertBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"));
            StatusAlertTitle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
            StatusAlertDesc.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
            StatusAlertTitle.Text = "自动同步已开启，但设置未完成";
        }
        else if (status.Enabled)
        {
            StatusAlertBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
            StatusAlertBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6EE7B7"));
            StatusAlertTitle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
            StatusAlertDesc.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
            StatusAlertTitle.Text = "自动同步已开启";
        }
        else
        {
            StatusAlertBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFBEB"));
            StatusAlertBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCD34D"));
            StatusAlertTitle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E"));
            StatusAlertDesc.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E"));
            StatusAlertTitle.Text = "自动同步未开启";
        }

        KpiConfigText.Text = status.ConfigurationComplete ? "已完成" : "未完成";
        KpiStoreIdSubText.Text = $"门店：{(string.IsNullOrWhiteSpace(status.StoreId) ? "未设置" : status.StoreId)}";

        KpiQueueText.Text = $"{status.Pending} / {status.Failed}";
        KpiQueueText.Foreground = status.Failed > 0
            ? (Brush)FindResource("DangerBrush")
            : (Brush)FindResource("TextPrimaryBrush");
        KpiProcessingSubText.Text = $"正在同步：{status.Processing}";

        KpiSentText.Text = status.Sent.ToString();
        KpiLastSentSubText.Text = $"最近：{FormatLocalTime(status.LastSentAtUtc)}";

        var bootstrapLabel = FormatBootstrapStatus(status.BootstrapStatus);
        var enqueued = status.BootstrapTotalEnqueued ?? 0;
        KpiBootstrapText.Text = enqueued > 0 ? $"{bootstrapLabel}（{enqueued}）" : bootstrapLabel;
        KpiBootstrapSubText.Text = $"完成：{FormatLocalTime(status.BootstrapCompletedAtUtc)}";

        TestConnectionButton.IsEnabled = canManage && status.ConfigurationComplete;
        DispatchNowButton.IsEnabled = canManage && status.Enabled && status.ConfigurationComplete;
        RepairButton.IsEnabled = canManage && status.Enabled && status.ConfigurationComplete;
    }

    private bool CanManage()
        => _session.AdminUser is not null
           && (_session.AdminUser.IsAdmin || _session.HasAdminPermission(PermissionCatalog.StoreEdit));

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
    }

    private void OnPasswordFieldChanged(object sender, RoutedEventArgs e)
    {
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
    }

    private async void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || !ReferenceEquals(e.Source, MainTabs)) return;
        if (MainTabs.SelectedIndex == 1)
        {
            await ReloadLogsOnlyAsync();
        }
    }

    private async void OnLogFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _currentPage = 1;
        await ReloadLogsOnlyAsync();
    }

    private async void OnLogSearchClick(object sender, RoutedEventArgs e)
    {
        _currentPage = 1;
        await ReloadLogsOnlyAsync();
    }

    private async void OnLogRefreshClick(object sender, RoutedEventArgs e)
    {
        LogRefreshButton.IsEnabled = false;
        try
        {
            await ReloadStatusAndLogsAsync();
            FeedbackBar.Show(FeedbackLevel.Info, "同步日志已刷新。");
        }
        finally
        {
            LogRefreshButton.IsEnabled = true;
        }
    }

    private async void OnLogPageChanged(int page, int pageSize)
    {
        _currentPage = page;
        _pageSize = pageSize;
        await ReloadLogsOnlyAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        try
        {
            await ReloadStatusAndLogsAsync();
            FeedbackBar.Show(FeedbackLevel.Info, "NexPos云同步状态与日志已刷新。");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        try
        {
            var signingSecret = _signingSecretVisible ? SigningSecretTextBox.Text : SigningSecretPasswordBox.Password;
            var searchSecret = _searchSecretVisible ? SearchSecretTextBox.Text : SearchSecretPasswordBox.Password;

            using (_session.BeginAdminScope())
            {
                var updated = await _cloudSyncService.SaveConfigAsync(new SaveMemberCloudSyncConfigRequest(
                    Endpoint: EndpointBox.Text,
                    StoreId: StoreIdBox.Text,
                    SigningSecretBase64: string.IsNullOrWhiteSpace(signingSecret) ? null : signingSecret,
                    SearchHmacSecretBase64: string.IsNullOrWhiteSpace(searchSecret) ? null : searchSecret,
                    Enabled: EnabledCheckBox.IsChecked == true));

                ApplyConfigToForm(updated);
                var status = await _cloudSyncService.GetStatusAsync();
                ApplyStatus(status);
            }

            await ReloadLogsOnlyAsync();
            FeedbackBar.Show(FeedbackLevel.Success, "NexPos云同步设置已保存。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"保存失败：{ex.Message}");
        }
        finally
        {
            SaveButton.IsEnabled = CanManage();
        }
    }

    private async void OnToggleSigningSecretClick(object sender, RoutedEventArgs e)
    {
        if (_signingSecretVisible)
        {
            _suppressDirty = true;
            SigningSecretTextBox.Text = string.Empty;
            SigningSecretPasswordBox.Password = string.Empty;
            SigningSecretTextBox.Visibility = Visibility.Collapsed;
            SigningSecretPasswordBox.Visibility = Visibility.Visible;
            ToggleSigningSecretButton.Content = "显示";
            _signingSecretVisible = false;
            _suppressDirty = false;
            return;
        }

        ToggleSigningSecretButton.IsEnabled = false;
        try
        {
            string? revealed;
            using (_session.BeginAdminScope())
            {
                revealed = (await _cloudSyncService.RevealSecretsAsync()).SigningSecretBase64;
            }

            _suppressDirty = true;
            _revealedSigningSecret = revealed ?? string.Empty;
            SigningSecretTextBox.Text = revealed ?? SigningSecretPasswordBox.Password;
            SigningSecretPasswordBox.Visibility = Visibility.Collapsed;
            SigningSecretTextBox.Visibility = Visibility.Visible;
            ToggleSigningSecretButton.Content = "隐藏";
            _signingSecretVisible = true;
            _suppressDirty = false;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取已保存密钥失败：{ex.Message}");
        }
        finally
        {
            ToggleSigningSecretButton.IsEnabled = CanManage();
        }
    }

    private async void OnToggleSearchSecretClick(object sender, RoutedEventArgs e)
    {
        if (_searchSecretVisible)
        {
            _suppressDirty = true;
            SearchSecretTextBox.Text = string.Empty;
            SearchSecretPasswordBox.Password = string.Empty;
            SearchSecretTextBox.Visibility = Visibility.Collapsed;
            SearchSecretPasswordBox.Visibility = Visibility.Visible;
            ToggleSearchSecretButton.Content = "显示";
            _searchSecretVisible = false;
            _suppressDirty = false;
            return;
        }

        ToggleSearchSecretButton.IsEnabled = false;
        try
        {
            string? revealed;
            using (_session.BeginAdminScope())
            {
                revealed = (await _cloudSyncService.RevealSecretsAsync()).SearchHmacSecretBase64;
            }

            _suppressDirty = true;
            _revealedSearchSecret = revealed ?? string.Empty;
            SearchSecretTextBox.Text = revealed ?? SearchSecretPasswordBox.Password;
            SearchSecretPasswordBox.Visibility = Visibility.Collapsed;
            SearchSecretTextBox.Visibility = Visibility.Visible;
            ToggleSearchSecretButton.Content = "隐藏";
            _searchSecretVisible = true;
            _suppressDirty = false;
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取已保存密钥失败：{ex.Message}");
        }
        finally
        {
            ToggleSearchSecretButton.IsEnabled = CanManage();
        }
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
    {
        TestConnectionButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _cloudSyncService.TestConnectionAsync();
            }

            FeedbackBar.Show(FeedbackLevel.Success, "云端服务连接正常，未同步会员资料。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"云端服务连接失败：{ex.Message}");
        }
        finally
        {
            TestConnectionButton.IsEnabled = CanManage() && _lastStatus?.ConfigurationComplete == true;
        }
    }

    private async void OnDispatchNowClick(object sender, RoutedEventArgs e)
    {
        DispatchNowButton.IsEnabled = false;
        try
        {
            int count;
            using (_session.BeginAdminScope())
            {
                count = await _cloudSyncService.DispatchNowAsync();
                var status = await _cloudSyncService.GetStatusAsync();
                ApplyStatus(status);
            }

            await ReloadLogsOnlyAsync();
            FeedbackBar.Show(FeedbackLevel.Success, count > 0 ? $"已执行一轮同步（本次推送 {count} 条）。" : "已执行一轮同步，当前无待发送变更。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"立即同步失败：{ex.Message}");
            await ReloadStatusAndLogsAsync();
        }
        finally
        {
            DispatchNowButton.IsEnabled = CanManage() && _lastStatus?.Enabled == true && _lastStatus?.ConfigurationComplete == true;
        }
    }

    private async void OnBeginRepairClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (!NebulaConfirmDialog.Confirm(
                owner,
                "重新同步全部会员",
                "将把全部会员资料重新同步到云端（包括已删除记录）；不会修改本机会员资料。",
                "开始重新同步"))
        {
            return;
        }

        RepairButton.IsEnabled = false;
        try
        {
            using (_session.BeginAdminScope())
            {
                await _cloudSyncService.BeginRepairAsync();
                var status = await _cloudSyncService.GetStatusAsync();
                ApplyStatus(status);
            }

            await ReloadLogsOnlyAsync();
            FeedbackBar.Show(FeedbackLevel.Success, "已开始重新同步全部会员资料，系统将在后台自动完成。");
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"重新同步未能启动：{ex.Message}");
        }
        finally
        {
            RepairButton.IsEnabled = CanManage() && _lastStatus?.Enabled == true && _lastStatus?.ConfigurationComplete == true;
        }
    }

    private static string FormatBootstrapStatus(string? value) => value switch
    {
        "COMPLETED" => "已完成",
        "REPAIRING" => "正在重新同步",
        "PENDING" or "RUNNING" => "进行中",
        _ => "等待开始"
    };

    private static string FormatLocalTime(DateTime? utc)
    {
        if (utc is null)
        {
            return "—";
        }

        var dt = utc.Value.Kind == DateTimeKind.Utc
            ? utc.Value.ToLocalTime()
            : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime();
        return dt.ToString("yyyy-MM-dd HH:mm:ss");
    }
}
