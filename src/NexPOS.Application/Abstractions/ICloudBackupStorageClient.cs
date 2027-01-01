namespace NexPOS.Application.Abstractions;

public sealed record CloudBackupConnectionInfo(
    string Protocol,
    string Endpoint,
    string BucketName,
    string KeyPrefix,
    string AccessKeyId,
    string SecretAccessKey);

public sealed record CloudBackupRemoteObject(
    string ObjectKey,
    string FileName,
    long SizeBytes,
    DateTime LastModifiedUtc);

/// <summary>
/// S3 兼容对象存储（Cloudflare R2 / OSS / COS / MinIO）轻量化客户端契约。
/// </summary>
public interface ICloudBackupStorageClient
{
    Task TestConnectionAsync(CloudBackupConnectionInfo connection, CancellationToken ct = default);

    Task UploadFileAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        string localFilePath,
        CancellationToken ct = default);

    Task<IReadOnlyList<CloudBackupRemoteObject>> ListObjectsAsync(
        CloudBackupConnectionInfo connection,
        string prefix,
        CancellationToken ct = default);

    Task DownloadFileAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        string destinationFilePath,
        CancellationToken ct = default);

    Task DeleteObjectAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        CancellationToken ct = default);
}
