namespace NexPOS.Application.Abstractions;

public sealed record BackupManifestFileEntry(
    string RelativePath,
    long SizeBytes,
    string Sha256);

public sealed record BackupManifest(
    int FormatVersion,
    string AppName,
    string AppVersion,
    string DbMigrationVersion,
    string Kind,
    DateTime CreatedAtUtc,
    IReadOnlyList<BackupManifestFileEntry> Files);

public sealed record BackupCreateResult(
    string ArchivePath,
    BackupManifest Manifest);

public sealed record BackupVerificationResult(
    bool IsValid,
    string ArchivePath,
    BackupManifest? Manifest,
    string? FailureReason);

public sealed record BackupRestoreResult(
    bool Succeeded,
    string RestoredFromArchive,
    string? PreRestoreBackupPath,
    bool RolledBackOnFailure,
    string? FailureReason);

public sealed record BackupArchiveSummary(
    string FileName,
    string FullPath,
    string Kind,
    long SizeBytes,
    DateTime LastWriteTimeLocal);

/// <summary>
/// 热备、校验与防中断分阶段恢复契约。
/// </summary>
public interface IBackupService
{
    string BackupDirectoryPath { get; }
    string DefaultBackupDirectoryPath { get; }
    string AssetsDirectoryPath { get; }

    string SetBackupDirectory(string? directoryPath);

    IReadOnlyList<BackupArchiveSummary> ListLocalBackups();

    Task<BackupCreateResult> CreateBackupAsync(
        string? destinationZipPath = null,
        string kind = "Manual",
        CancellationToken ct = default);

    Task<BackupVerificationResult> VerifyBackupAsync(
        string zipPath,
        CancellationToken ct = default);

    Task<BackupRestoreResult> RestoreBackupAsync(
        string zipPath,
        CancellationToken ct = default);

    Task<bool> TryRecoverInterruptedRestoreAsync(CancellationToken ct = default);
}
