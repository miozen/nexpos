using NexPOS.Application.Abstractions;
using NexPOS.Domain.System;

namespace NexPOS.Infrastructure.Backup;

/// <summary>
/// 按配置协议自动分发至 WebDAV（默认，兼容 R2 Worker）或 S3 / R2 直连客户端。
/// </summary>
public sealed class RoutingCloudBackupStorageClient : ICloudBackupStorageClient
{
    private readonly WebDavCloudBackupStorageClient _webDav;
    private readonly S3CloudBackupStorageClient _s3;

    public RoutingCloudBackupStorageClient(
        WebDavCloudBackupStorageClient webDav,
        S3CloudBackupStorageClient s3)
    {
        _webDav = webDav;
        _s3 = s3;
    }

    private ICloudBackupStorageClient Resolve(CloudBackupConnectionInfo connection)
        => string.Equals(connection.Protocol, CloudBackupConfig.ProtocolS3, StringComparison.OrdinalIgnoreCase)
            ? _s3
            : _webDav;

    public Task TestConnectionAsync(CloudBackupConnectionInfo connection, CancellationToken ct = default)
        => Resolve(connection).TestConnectionAsync(connection, ct);

    public Task UploadFileAsync(CloudBackupConnectionInfo connection, string objectKey, string localFilePath, CancellationToken ct = default)
        => Resolve(connection).UploadFileAsync(connection, objectKey, localFilePath, ct);

    public Task<IReadOnlyList<CloudBackupRemoteObject>> ListObjectsAsync(CloudBackupConnectionInfo connection, string prefix, CancellationToken ct = default)
        => Resolve(connection).ListObjectsAsync(connection, prefix, ct);

    public Task DownloadFileAsync(CloudBackupConnectionInfo connection, string objectKey, string destinationFilePath, CancellationToken ct = default)
        => Resolve(connection).DownloadFileAsync(connection, objectKey, destinationFilePath, ct);

    public Task DeleteObjectAsync(CloudBackupConnectionInfo connection, string objectKey, CancellationToken ct = default)
        => Resolve(connection).DeleteObjectAsync(connection, objectKey, ct);
}
