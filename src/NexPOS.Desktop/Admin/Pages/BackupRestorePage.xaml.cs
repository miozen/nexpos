using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Desktop.Controls;

namespace NexPOS.Desktop.Admin.Pages;

public partial class BackupRestorePage : UserControl, IAdminPage
{
    private readonly BackupOperationService _backupService;
    private readonly CloudBackupService? _cloudBackupService;
    private readonly CurrentUserSession _session;
    private bool _busy;
    private bool _loadingCloud;
    private string? _savedCloudSnapshot;

    public BackupRestorePage(
        BackupOperationService backupService,
        CurrentUserSession session,
        CloudBackupService? cloudBackupService = null)
    {
        InitializeComponent();
        _backupService = backupService;
        _session = session;
        _cloudBackupService = cloudBackupService;
        Loaded += async (_, _) =>
        {
            AppendLog("INFO", "灾备与数据迁移引擎就绪，等待执行任务...");
            RefreshList();
            await LoadCloudConfigAsync();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysBackup;
    public bool HasUnsavedChanges => _busy || HasUnsavedCloudConfig();
    public string UnsavedChangesMessage => _busy
        ? "当前数据备份或导入任务正在执行中，强行离开将中断结果展示。确认仍要离开吗？"
        : "云端备份设置尚未保存，确定放弃修改并离开吗？";
    public void SaveState(AdminWorkspaceStateStore store) { }
    public void DisposePage() { }

    private void RefreshList()
    {
        try
        {
            IReadOnlyList<BackupArchiveSummary> list;
            string dir;
            using (_session.BeginAdminScope())
            {
                dir = _backupService.BackupDirectoryPath;
                list = _backupService.ListLocalBackups();
            }

            BackupDirHintText.Text = $"备份位置：{dir}";
            BackupDirHintText.ToolTip = dir;
            BackupsGrid.ItemsSource = list.Select(x => new BackupRow(x)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取本地备份目录失败：{ex.Message}");
        }
    }

    private void OnChangeDirClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFolderDialog
        {
            Title = "选择本地备份保存目录"
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        try
        {
            string updated;
            using (_session.BeginAdminScope())
            {
                updated = _backupService.SetBackupDirectory(dlg.FolderName);
            }

            AppendLog("SUCCESS", $"本地备份目录已修改为：{updated}");
            FeedbackBar.Show(FeedbackLevel.Success, "本地备份目录已更新。");
            RefreshList();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"修改备份目录失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"修改备份目录失败：{ex.Message}");
        }
    }

    private void OnResetDirClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            string restored;
            using (_session.BeginAdminScope())
            {
                restored = _backupService.SetBackupDirectory(null);
            }

            AppendLog("INFO", $"已恢复默认备份目录：{restored}");
            FeedbackBar.Show(FeedbackLevel.Info, "已恢复默认备份目录。");
            RefreshList();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"恢复默认目录失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"恢复默认目录失败：{ex.Message}");
        }
    }

    private async void OnCreateBackupClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        AppendLog("INFO", "开始执行 SQLite 在线热备与 SHA-256 清单封包...");
        try
        {
            BackupCreateResult result;
            using (_session.BeginAdminScope())
            {
                result = await _backupService.CreateManualBackupAsync();
            }

            AppendLog("SUCCESS", $"热备完成：{Path.GetFileName(result.ArchivePath)}（包含 {result.Manifest.Files.Count} 个文件，迁移版本 {result.Manifest.DbMigrationVersion}）");
            FeedbackBar.Show(FeedbackLevel.Success, "在线热备创建成功，已生成 SHA-256 完整性校验清单。");
            RefreshList();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"热备失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"热备失败：{ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnVerifyRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { DataContext: BackupRow row }) return;
        SetBusy(true);
        AppendLog("INFO", $"正在校验归档完整性：{row.FileName}...");
        try
        {
            BackupVerificationResult res;
            using (_session.BeginAdminScope())
            {
                res = await _backupService.VerifyBackupAsync(row.FullPath);
            }

            if (res.IsValid && res.Manifest is not null)
            {
                AppendLog("SUCCESS", $"校验通过：{row.FileName}（格式 v{res.Manifest.FormatVersion}，应用 {res.Manifest.AppName}，共 {res.Manifest.Files.Count} 个文件 SHA-256 匹配）");
                FeedbackBar.Show(FeedbackLevel.Success, $"备份包「{row.FileName}」完整性校验通过。");
            }
            else
            {
                AppendLog("ERROR", $"校验失败：{res.FailureReason}");
                FeedbackBar.Show(FeedbackLevel.Error, $"校验不通过：{res.FailureReason}");
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"校验异常：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"校验异常：{ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnExportRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BackupRow row }) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出备份副本（建议保存至 U 盘或外置存储）",
            Filter = "ZIP 备份归档 (*.zip)|*.zip",
            FileName = row.FileName
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            using (_session.BeginAdminScope())
            {
                await _backupService.ExportBackupCopyAsync(row.FullPath, dlg.FileName);
            }

            AppendLog("SUCCESS", $"已导出副本至：{dlg.FileName}");
            FeedbackBar.Show(FeedbackLevel.Success, "备份副本导出成功。");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"导出失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"导出失败：{ex.Message}");
        }
    }

    private async void OnRestoreFromFileClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择要恢复的 NexPOS 标准备份归档",
            Filter = "ZIP 备份归档 (*.zip)|*.zip"
        };
        if (dlg.ShowDialog() != true) return;
        await ExecuteRestoreFlowAsync(dlg.FileName);
    }

    private async void OnRestoreRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { DataContext: BackupRow row }) return;
        await ExecuteRestoreFlowAsync(row.FullPath);
    }

    private async Task ExecuteRestoreFlowAsync(string zipPath)
    {
        SetBusy(true);
        var fileName = Path.GetFileName(zipPath);
        AppendLog("INFO", $"正在预检待恢复归档：{fileName}...");
        try
        {
            BackupVerificationResult verify;
            using (_session.BeginAdminScope())
            {
                verify = await _backupService.VerifyBackupAsync(zipPath);
            }

            if (!verify.IsValid || verify.Manifest is null)
            {
                AppendLog("ERROR", $"预检失败，已阻止恢复：{verify.FailureReason}");
                FeedbackBar.Show(FeedbackLevel.Error, $"备份包校验不通过，已取消恢复：{verify.FailureReason}");
                return;
            }

            AppendLog("INFO", $"预检通过（归档时间 {verify.Manifest.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}，迁移版本 {verify.Manifest.DbMigrationVersion}）。等待管理员高危确认...");

            var confirmed = NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "确认执行数据覆盖恢复",
                $"即将使用归档「{fileName}」覆盖当前数据库与图片资产。\n\n" +
                $"• 恢复前系统将自动先创建一份恢复前保护快照；\n" +
                $"• 若恢复过程意外中断，下次启动将自动回滚；\n" +
                $"• 恢复完成后请重启 NexPOS 以刷新全部内存与连接。\n\n确认立即执行恢复吗？",
                confirmText: "确认覆写恢复",
                isDanger: true);

            if (!confirmed)
            {
                AppendLog("WARN", "管理员已取消数据恢复操作。");
                return;
            }

            AppendLog("INFO", "正在生成恢复前保护点并执行原子级替换恢复...");
            BackupRestoreResult result;
            using (_session.BeginAdminScope())
            {
                result = await _backupService.RestoreBackupAsync(zipPath);
            }

            if (result.Succeeded)
            {
                AppendLog("SUCCESS", $"恢复成功！已保留回退点：{Path.GetFileName(result.PreRestoreBackupPath)}");
                FeedbackBar.Show(FeedbackLevel.Success, "数据恢复成功！请立即关闭并重新启动 NexPOS。");
                RefreshList();
            }
            else
            {
                AppendLog("ERROR", $"恢复失败（已自动回滚={result.RolledBackOnFailure}）：{result.FailureReason}");
                FeedbackBar.Show(FeedbackLevel.Error, $"恢复失败：{result.FailureReason}");
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"恢复异常：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"恢复异常：{ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnLegacyDryRunClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择旧版 MoneyPOS 备份包（仅对账预检，不改动当前数据）",
            Filter = "MoneyPOS 备份包 (*.zip)|*.zip"
        };
        if (dlg.ShowDialog() != true) return;
        await ExecuteLegacyMigrationAsync(dlg.FileName, switchToLive: false);
    }

    private async void OnLegacyMigrateClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择旧版 MoneyPOS 备份包（导入并切换）",
            Filter = "MoneyPOS 备份包 (*.zip)|*.zip"
        };
        if (dlg.ShowDialog() != true) return;

        var confirmed = NebulaConfirmDialog.Confirm(
            Window.GetWindow(this),
            "确认导入旧版历史数据",
            $"即将从「{Path.GetFileName(dlg.FileName)}」导入历史数据并替换当前数据库与图片资产。\n\n" +
            "• 先在隔离环境完成逐表行数与核心金额/库存零误差对账，校验不通过将自动中止；\n" +
            "• 切换前自动创建恢复前保护快照，并保留当前管理员登录密码；\n" +
            "• 导入完成后云同步将保持关闭状态，请重启 NexPOS 生效。\n\n确认立即执行导入吗？",
            confirmText: "确认导入并切换",
            isDanger: true);
        if (!confirmed)
        {
            AppendLog("WARN", "管理员已取消旧版历史数据导入。");
            return;
        }

        await ExecuteLegacyMigrationAsync(dlg.FileName, switchToLive: true);
    }

    private async Task ExecuteLegacyMigrationAsync(string zipPath, bool switchToLive)
    {
        SetBusy(true);
        var mode = switchToLive ? "导入并切换" : "对账预检";
        AppendLog("INFO", $"开始执行旧版数据{mode}：{Path.GetFileName(zipPath)}");
        var progress = new Progress<string>(msg => AppendLog("STEP", msg));
        try
        {
            LegacyMigrationReport report;
            using (_session.BeginAdminScope())
            {
                report = switchToLive
                    ? await _backupService.MigrateLegacyBackupAsync(zipPath, progress)
                    : await _backupService.DryRunLegacyMigrationAsync(zipPath, progress);
            }

            AppendLog(report.Succeeded ? "SUCCESS" : "ERROR", report.SummaryText);
            foreach (var m in report.Metrics)
            {
                AppendLog(m.Matched ? "METRIC" : "ERROR",
                    $"  [{(m.Matched ? "OK" : "DIFF")}] {m.MetricName}：源={m.SourceValue:0.###} / 目标={m.TargetValue:0.###} / 差={m.Diff:0.###}");
            }

            var nonEmptyDirect = report.Tables.Where(t => t.Category == "直接迁移" && (t.SourceRowCount > 0 || !t.RowCountMatched)).ToList();
            AppendLog("INFO", $"核心业务表核对（共 {nonEmptyDirect.Count} 张）：");
            foreach (var t in nonEmptyDirect)
            {
                AppendLog(t.RowCountMatched ? "TABLE" : "ERROR",
                    $"  [{(t.RowCountMatched ? "OK" : "DIFF")}] {t.SourceTable} -> {t.TargetTable}：源 {t.SourceRowCount} 行 / 目标 {t.TargetRowCount} 行");
            }

            foreach (var w in report.Warnings)
            {
                AppendLog("WARN", $"  提示：{w}");
            }

            if (report.SwitchedToLive)
            {
                AppendLog("SUCCESS", $"数据导入与切换完成！已生成恢复前保护点：{Path.GetFileName(report.PreRestoreZipPath)}");
                FeedbackBar.Show(FeedbackLevel.Success, "旧版历史数据导入成功（零误差对账通过）！请关闭并重启 NexPOS。");
                RefreshList();
            }
            else if (report.Succeeded)
            {
                FeedbackBar.Show(FeedbackLevel.Success, "对账预检通过（零误差），可以点击「导入并切换」正式导入。");
            }
            else
            {
                FeedbackBar.Show(FeedbackLevel.Error, "对账预检发现差异，请查看下方执行日志。");
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"旧版数据{mode}失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, $"{mode}失败：{ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnOpenDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir;
            using (_session.BeginAdminScope())
            {
                dir = _backupService.BackupDirectoryPath;
            }

            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Warning, $"无法打开目录：{ex.Message}");
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnCreateBackup.IsEnabled = !busy;
        BtnRestoreZip.IsEnabled = !busy;
        BtnLegacyDryRun.IsEnabled = !busy;
        BtnLegacyMigrate.IsEnabled = !busy;
        BtnChangeDir.IsEnabled = !busy;
        BtnResetDir.IsEnabled = !busy;
        BtnCloudSave.IsEnabled = !busy && _cloudBackupService is not null;
        BtnCloudTest.IsEnabled = !busy && _cloudBackupService is not null;
        BtnCloudBackupNow.IsEnabled = !busy && _cloudBackupService is not null;
        BtnCloudRefresh.IsEnabled = !busy && _cloudBackupService is not null;
    }

    private bool HasUnsavedCloudConfig()
        => !_loadingCloud
           && _savedCloudSnapshot is not null
           && !string.Equals(CaptureCloudConfigSnapshot(), _savedCloudSnapshot, StringComparison.Ordinal);

    private string CaptureCloudConfigSnapshot()
        => string.Join("\u001F",
            GetSelectedCloudProtocol(),
            CloudBackupEnabledCheck.IsChecked == true ? "1" : "0",
            CloudEndpointBox.Text,
            CloudBucketBox.Text,
            CloudPrefixBox.Text,
            CloudAccessKeyBox.Text,
            CloudSecretBox.Password,
            CloudPassphraseBox.Password,
            CloudRetentionBox.Text);

    private string GetSelectedCloudProtocol()
        => (CloudProtocolCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? NexPOS.Domain.System.CloudBackupConfig.ProtocolWebDav;

    private bool _cloudSecretConfigured;

    private void OnCloudProtocolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyCloudProtocolUi(GetSelectedCloudProtocol());
    }

    private void ApplyCloudProtocolUi(string protocol)
    {
        var isS3 = string.Equals(protocol, NexPOS.Domain.System.CloudBackupConfig.ProtocolS3, StringComparison.OrdinalIgnoreCase);
        CloudBucketPanel.Visibility = isS3 ? Visibility.Visible : Visibility.Collapsed;
        CloudBucketCol.Width = isS3 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        CloudBucketGapCol.Width = isS3 ? new GridLength(12) : new GridLength(0);
        CloudEndpointLabel.Text = isS3 ? "服务地址（Endpoint）" : "服务地址（Worker 域名）";
        CloudAccessKeyLabel.Text = isS3 ? "Access Key ID" : "用户名";
        CloudSecretLabel.Text = isS3
            ? (_cloudSecretConfigured ? "Secret Access Key（已设置，留空不变）" : "Secret Access Key")
            : (_cloudSecretConfigured ? "密码（已设置，留空不变）" : "密码");
    }

    private async Task LoadCloudConfigAsync()
    {
        if (_cloudBackupService is null)
        {
            CloudBackupStatusText.Text = "当前运行模式未注入云备份服务。";
            SetBusy(false);
            return;
        }

        _loadingCloud = true;
        try
        {
            CloudBackupConfigView cfg;
            using (_session.BeginAdminScope())
            {
                cfg = await _cloudBackupService.GetConfigAsync();
            }

            ApplyCloudConfig(cfg);
        }
        catch (Exception ex)
        {
            AppendLog("WARN", $"读取云端备份配置失败：{ex.Message}");
        }
        finally
        {
            _loadingCloud = false;
            _savedCloudSnapshot = CaptureCloudConfigSnapshot();
            SetBusy(false);
        }
    }

    private void ApplyCloudConfig(CloudBackupConfigView cfg)
    {
        _cloudSecretConfigured = cfg.SecretAccessKeyConfigured;
        var isS3 = string.Equals(cfg.Protocol, NexPOS.Domain.System.CloudBackupConfig.ProtocolS3, StringComparison.OrdinalIgnoreCase);
        CloudProtocolCombo.SelectedIndex = isS3 ? 1 : 0;
        ApplyCloudProtocolUi(cfg.Protocol);

        CloudBackupEnabledCheck.IsChecked = cfg.Enabled;
        CloudEndpointBox.Text = cfg.Endpoint;
        CloudBucketBox.Text = cfg.BucketName;
        CloudPrefixBox.Text = cfg.KeyPrefix;
        CloudAccessKeyBox.Text = cfg.AccessKeyId;
        CloudSecretBox.Password = string.Empty;
        CloudPassphraseBox.Password = string.Empty;
        CloudRetentionBox.Text = cfg.RetentionCount.ToString();

        CloudPassphraseLabel.Text = cfg.EncryptionPassphraseConfigured
            ? "备份加密口令（已设置，留空不变）"
            : "备份加密口令（请牢记）";

        if (cfg.LastSuccessAtUtc.HasValue)
        {
            var localTime = cfg.LastSuccessAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            CloudBackupStatusText.Text = $"最近上传：{localTime}（{cfg.LastUploadedFileName}）";
        }
        else if (!string.IsNullOrWhiteSpace(cfg.LastError))
        {
            CloudBackupStatusText.Text = $"上次上传失败：{cfg.LastError}";
        }
        else
        {
            CloudBackupStatusText.Text = "将全量数据库与商品图片在本地 AES-256-GCM 加密后上传至云端对象存储。";
        }
    }

    private async void OnCloudSaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (!int.TryParse(CloudRetentionBox.Text.Trim(), out var retention))
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "保留份数请输入 7 到 365 之间的整数。");
            return;
        }

        SetBusy(true);
        try
        {
            CloudBackupConfigView updated;
            using (_session.BeginAdminScope())
            {
                updated = await _cloudBackupService.SaveConfigAsync(new SaveCloudBackupConfigRequest(
                    Enabled: CloudBackupEnabledCheck.IsChecked == true,
                    Protocol: GetSelectedCloudProtocol(),
                    Endpoint: CloudEndpointBox.Text,
                    BucketName: CloudBucketBox.Text,
                    KeyPrefix: CloudPrefixBox.Text,
                    AccessKeyId: CloudAccessKeyBox.Text,
                    SecretAccessKey: string.IsNullOrWhiteSpace(CloudSecretBox.Password) ? null : CloudSecretBox.Password,
                    EncryptionPassphrase: string.IsNullOrWhiteSpace(CloudPassphraseBox.Password) ? null : CloudPassphraseBox.Password,
                    RetentionCount: retention));
            }

            _loadingCloud = true;
            ApplyCloudConfig(updated);
            _loadingCloud = false;
            _savedCloudSnapshot = CaptureCloudConfigSnapshot();

            AppendLog("SUCCESS", "云端备份设置已保存。");
            FeedbackBar.Show(FeedbackLevel.Success, "云端备份设置已保存生效。");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"保存云端备份设置失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCloudTestClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (HasUnsavedCloudConfig())
        {
            FeedbackBar.Show(FeedbackLevel.Warning, "请先保存当前修改后的云端设置，再执行连接测试。");
            return;
        }

        SetBusy(true);
        AppendLog("INFO", "正在测试云端对象存储连接...");
        try
        {
            using (_session.BeginAdminScope())
            {
                await _cloudBackupService.TestConnectionAsync();
            }

            AppendLog("SUCCESS", "云端存储连接测试通过。");
            FeedbackBar.Show(FeedbackLevel.Success, "云端存储连接正常。");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"云端连接测试失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCloudBackupNowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        SetBusy(true);
        AppendLog("INFO", "开始创建本地热备、AES-256-GCM 加密并上传至云端...");
        try
        {
            CloudBackupUploadResult result;
            using (_session.BeginAdminScope())
            {
                result = await _cloudBackupService.CreateAndUploadBackupAsync();
            }

            var sizeMb = result.EncryptedSizeBytes / 1024.0 / 1024.0;
            AppendLog("SUCCESS", $"云端备份上传成功：{result.RemoteFileName}（{sizeMb:0.##} MB，已清理超期旧包 {result.PrunedRemoteCount} 份）。");
            FeedbackBar.Show(FeedbackLevel.Success, $"云端加密备份已完成：{result.RemoteFileName}");
            RefreshList();
            await LoadCloudConfigAsync();
            await RefreshCloudListCoreAsync();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"云端备份上传失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnUploadLocalRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (sender is not Button { DataContext: BackupRow row }) return;

        SetBusy(true);
        AppendLog("INFO", $"正在加密并上传本地归档：{row.FileName} ...");
        try
        {
            CloudBackupUploadResult result;
            using (_session.BeginAdminScope())
            {
                result = await _cloudBackupService.UploadExistingLocalBackupAsync(row.FullPath);
            }

            AppendLog("SUCCESS", $"已上传至云端：{result.RemoteFileName}（清理超期旧包 {result.PrunedRemoteCount} 份）。");
            FeedbackBar.Show(FeedbackLevel.Success, $"已加密上传至云端：{result.RemoteFileName}");
            await LoadCloudConfigAsync();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"上传本地归档失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCloudRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        SetBusy(true);
        try
        {
            await RefreshCloudListCoreAsync();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"刷新云端列表失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshCloudListCoreAsync()
    {
        if (_cloudBackupService is null) return;
        IReadOnlyList<CloudBackupRemoteObject> items;
        using (_session.BeginAdminScope())
        {
            items = await _cloudBackupService.ListRemoteBackupsAsync();
        }

        CloudBackupsGrid.ItemsSource = items.Select(x => new CloudBackupRow(x)).ToList();
        AppendLog("INFO", $"云端归档列表已刷新，共 {items.Count} 份加密备份。");
    }

    private async void OnCloudDownloadRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (sender is not Button { DataContext: CloudBackupRow row }) return;

        var suggestedName = row.FileName.EndsWith(".enc", StringComparison.OrdinalIgnoreCase)
            ? row.FileName[..^4]
            : row.FileName + ".zip";
        var dlg = new SaveFileDialog
        {
            Title = "下载并解密云端备份到本地",
            Filter = "NexPOS 备份归档 (*.zip)|*.zip",
            FileName = suggestedName
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;

        SetBusy(true);
        AppendLog("INFO", $"正在下载并解密云端备份：{row.FileName} ...");
        try
        {
            string savedPath;
            using (_session.BeginAdminScope())
            {
                savedPath = await _cloudBackupService.DownloadAndDecryptBackupAsync(row.ObjectKey, dlg.FileName);
            }

            AppendLog("SUCCESS", $"已解密校验并保存至：{savedPath}");
            FeedbackBar.Show(FeedbackLevel.Success, "云端备份已解密并校验通过。");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"下载解密失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCloudRestoreRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (sender is not Button { DataContext: CloudBackupRow row }) return;

        if (!NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "确认从云端恢复全库",
                $"确定下载、解密并用云端归档「{row.FileName}」覆写当前门店全部数据吗？\n\n恢复前将自动在本地生成恢复前保护快照，异常中断可自动回滚。",
                confirmText: "确认恢复",
                isDanger: true))
        {
            return;
        }

        SetBusy(true);
        AppendLog("WARN", $"开始从云端下载解密并恢复：{row.FileName} ...");
        try
        {
            BackupRestoreResult result;
            using (_session.BeginAdminScope())
            {
                result = await _cloudBackupService.RestoreFromRemoteBackupAsync(row.ObjectKey);
            }

            if (result.Succeeded)
            {
                AppendLog("SUCCESS", $"云端全库恢复成功！恢复前本地保护快照：{result.PreRestoreBackupPath}");
                FeedbackBar.Show(FeedbackLevel.Success, "云端全库恢复成功，建议重新登录以刷新全部缓存。", autoHide: false);
                RefreshList();
            }
            else
            {
                AppendLog("ERROR", $"云端恢复失败：{result.FailureReason}");
                FeedbackBar.Show(FeedbackLevel.Error, $"云端恢复失败：{result.FailureReason}");
            }
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"云端恢复异常：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCloudDeleteRowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _cloudBackupService is null) return;
        if (sender is not Button { DataContext: CloudBackupRow row }) return;

        if (!NebulaConfirmDialog.Confirm(
                Window.GetWindow(this),
                "删除云端备份",
                $"确定永久删除云端归档「{row.FileName}」吗？该操作不可恢复。",
                confirmText: "确认删除",
                isDanger: true))
        {
            return;
        }

        SetBusy(true);
        try
        {
            using (_session.BeginAdminScope())
            {
                await _cloudBackupService.DeleteRemoteBackupAsync(row.ObjectKey);
            }

            AppendLog("INFO", $"已删除云端备份：{row.FileName}");
            FeedbackBar.Show(FeedbackLevel.Success, "已删除指定云端备份。");
            await RefreshCloudListCoreAsync();
        }
        catch (Exception ex)
        {
            AppendLog("ERROR", $"删除云端备份失败：{ex.Message}");
            FeedbackBar.Show(FeedbackLevel.Error, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private sealed class CloudBackupRow(CloudBackupRemoteObject item)
    {
        public string ObjectKey => item.ObjectKey;
        public string FileName => item.FileName;
        public string SizeText => item.SizeBytes >= 1024 * 1024
            ? $"{item.SizeBytes / 1024.0 / 1024.0:0.##} MB"
            : $"{Math.Max(1, item.SizeBytes / 1024.0):0.#} KB";
        public string TimeText => item.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }

    private void AppendLog(string level, string msg)
    {
        ConsoleLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] [{level}] {msg}{Environment.NewLine}");
        ConsoleLogBox.ScrollToEnd();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshList();
    private void OnClearLogClick(object sender, RoutedEventArgs e) => ConsoleLogBox.Clear();

    private sealed class BackupRow(BackupArchiveSummary item)
    {
        public string FileName => item.FileName;
        public string FullPath => item.FullPath;
        public string Kind => item.Kind;
        public string SizeText => item.SizeBytes >= 1024 * 1024
            ? $"{item.SizeBytes / 1024.0 / 1024.0:0.##} MB"
            : $"{Math.Max(1, item.SizeBytes / 1024.0):0.#} KB";
        public string TimeText => item.LastWriteTimeLocal.ToString("yyyy-MM-dd HH:mm:ss");
    }
}
