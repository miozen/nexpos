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
    private readonly CurrentUserSession _session;
    private bool _busy;

    public BackupRestorePage(BackupOperationService backupService, CurrentUserSession session)
    {
        InitializeComponent();
        _backupService = backupService;
        _session = session;
        Loaded += (_, _) =>
        {
            AppendLog("INFO", "灾备引擎就绪，等待执行任务...");
            RefreshList();
        };
    }

    public string PageKey => AdminMenuTreeBuilder.KeySysBackup;
    public bool HasUnsavedChanges => _busy;
    public string UnsavedChangesMessage => "正在执行数据备份或恢复操作，请等待任务完成后再离开。";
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

            BackupDirHintText.Text = $"目录：{dir}";
            BackupsGrid.ItemsSource = list.Select(x => new BackupRow(x)).ToList();
        }
        catch (Exception ex)
        {
            FeedbackBar.Show(FeedbackLevel.Error, $"读取本地备份目录失败：{ex.Message}");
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
            Title = "选择要恢复的 NexPOS / WanxiangPOS 备份归档",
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
                "高危操作：确认执行数据覆盖恢复",
                $"即将使用归档「{fileName}」覆盖当前数据库与媒体文件。\n\n" +
                $"• 恢复前系统将自动先创建一份 PreRestore 保护快照；\n" +
                $"• 若恢复过程意外中断，下次启动将自动回滚；\n" +
                $"• 恢复完成后请重启 NexPOS 以刷新全部内存与连接。\n\n确认立即执行恢复吗？",
                confirmText: "确认覆写恢复",
                isDanger: true);

            if (!confirmed)
            {
                AppendLog("WARN", "管理员已取消数据恢复操作。");
                return;
            }

            AppendLog("INFO", "正在生成 PreRestore 保护点并执行原子级替换恢复...");
            BackupRestoreResult result;
            using (_session.BeginAdminScope())
            {
                result = await _backupService.RestoreBackupAsync(zipPath);
            }

            if (result.Succeeded)
            {
                AppendLog("SUCCESS", $"恢复成功！已保留回退点：{Path.GetFileName(result.PreRestoreBackupPath)}");
                FeedbackBar.Show(FeedbackLevel.Success, "数据恢复成功！为确保全系统数据一致，请立即关闭并重新启动 NexPOS。");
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
