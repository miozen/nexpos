using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class CloudBackupTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"nexpos_cloud_bk_{Guid.NewGuid():N}");

    [Fact]
    public async Task BackupArchiveCrypto_RoundTripsAndRejectsWrongPassphraseOrTampering()
    {
        Directory.CreateDirectory(_tempRoot);
        var plain = Path.Combine(_tempRoot, "sample.zip");
        var enc = Path.Combine(_tempRoot, "sample.zip.enc");
        var dec = Path.Combine(_tempRoot, "sample-out.zip");

        var originalBytes = new byte[4096];
        Random.Shared.NextBytes(originalBytes);
        await File.WriteAllBytesAsync(plain, originalBytes);

        await BackupArchiveCrypto.EncryptFileAsync(plain, enc, "StorePass#2027");
        var encBytes = await File.ReadAllBytesAsync(enc);
        Assert.Equal("NXBK", System.Text.Encoding.ASCII.GetString(encBytes, 0, 4));
        Assert.NotEqual(originalBytes, encBytes);

        await BackupArchiveCrypto.DecryptFileAsync(enc, dec, "StorePass#2027");
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(dec));

        // 错误口令拦截
        await Assert.ThrowsAsync<BusinessException>(() =>
            BackupArchiveCrypto.DecryptFileAsync(enc, dec, "WrongPass"));

        // 篡改密文 1 字节被 AES-GCM 拦截
        encBytes[^1] ^= 0xFF;
        var tampered = Path.Combine(_tempRoot, "tampered.zip.enc");
        await File.WriteAllBytesAsync(tampered, encBytes);
        await Assert.ThrowsAsync<BusinessException>(() =>
            BackupArchiveCrypto.DecryptFileAsync(tampered, dec, "StorePass#2027"));
    }

    [Fact]
    public async Task CloudBackupService_EncryptsUploadsPrunesAndRestoresFullDatabaseSafely()
    {
        var fakeStorage = new InMemoryCloudBackupStorageClient();
        var storage = WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, "data"),
            environmentName: "Testing");

        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        services.AddSingleton<ICloudBackupStorageClient>(fakeStorage);
        await using var sp = services.BuildServiceProvider();

        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await sp.GetRequiredService<AuthenticationService>().LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

        var storeConfig = sp.GetRequiredService<StoreConfigService>();
        var cloudBackup = sp.GetRequiredService<CloudBackupService>();

        // 1. 启用云备份时缺少口令被拒绝
        await Assert.ThrowsAsync<BusinessException>(() => cloudBackup.SaveConfigAsync(new SaveCloudBackupConfigRequest(
            Enabled: true,
            Protocol: "WEBDAV",
            Endpoint: "https://backup.example.com",
            BucketName: "",
            KeyPrefix: "nexpos",
            AccessKeyId: "admin",
            SecretAccessKey: "pass",
            EncryptionPassphrase: "",
            RetentionCount: 7)));

        // 2. 保存完整配置（默认 WebDAV，不需要 Bucket，保留份数设为最小值 7）
        var saved = await cloudBackup.SaveConfigAsync(new SaveCloudBackupConfigRequest(
            Enabled: true,
            Protocol: "WEBDAV",
            Endpoint: "https://backup.example.com",
            BucketName: "",
            KeyPrefix: "store-01",
            AccessKeyId: "ak-test",
            SecretAccessKey: "sk-test",
            EncryptionPassphrase: "MyStoreSecret!123",
            RetentionCount: 7));
        Assert.True(saved.Enabled);
        Assert.Equal("WEBDAV", saved.Protocol);
        Assert.True(saved.ConfigurationComplete);
        Assert.True(saved.SecretAccessKeyConfigured);
        Assert.True(saved.EncryptionPassphraseConfigured);

        // 留空密钥更新不覆盖既有密钥
        var kept = await cloudBackup.SaveConfigAsync(new SaveCloudBackupConfigRequest(
            Enabled: true,
            Protocol: "WEBDAV",
            Endpoint: "https://backup.example.com",
            BucketName: "",
            KeyPrefix: "store-01",
            AccessKeyId: "ak-test",
            SecretAccessKey: null,
            EncryptionPassphrase: null,
            RetentionCount: 7));
        Assert.True(kept.ConfigurationComplete);

        // 预置 7 份旧远端文件，验证上传第 8 份后自动清理 1 份最旧归档
        for (var i = 1; i <= 7; i++)
        {
            fakeStorage.SeedDummy($"store-01/NexPOS_Backup_2026010{i}_030000.zip.enc", new DateTime(2026, 1, i, 3, 0, 0, DateTimeKind.Utc));
        }

        // 写入业务数据（门店名称）
        await storeConfig.UpdateStoreInfoAsync(new UpdateStoreInfoRequest("星云旗舰店", null, null, "云备份测试", "13800000000", "示例路1号"));

        // 3. 创建本地热备并加密上传
        var upload = await cloudBackup.CreateAndUploadBackupAsync();
        Assert.EndsWith(".zip.enc", upload.RemoteFileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, upload.PrunedRemoteCount);

        var remoteList = await cloudBackup.ListRemoteBackupsAsync();
        Assert.Equal(7, remoteList.Count);
        Assert.Contains(remoteList, x => x.ObjectKey == upload.RemoteObjectKey);

        // 4. 篡改当前门店名称，再从云端解密恢复
        await storeConfig.UpdateStoreInfoAsync(new UpdateStoreInfoRequest("已篡改门店", null, null, null, null, null));
        var beforeRestore = await storeConfig.GetStoreSettingsAsync();
        Assert.Equal("已篡改门店", beforeRestore.Store.StoreName);

        var restore = await cloudBackup.RestoreFromRemoteBackupAsync(upload.RemoteObjectKey);
        Assert.True(restore.Succeeded, restore.FailureReason);
        Assert.NotNull(restore.PreRestoreBackupPath);

        var afterRestore = await storeConfig.GetStoreSettingsAsync();
        Assert.Equal("星云旗舰店", afterRestore.Store.StoreName);

        // 5. 修改为错误加密口令后，下载/恢复必须拦截且不损坏现库
        await cloudBackup.SaveConfigAsync(new SaveCloudBackupConfigRequest(
            Enabled: true,
            Protocol: "WEBDAV",
            Endpoint: "https://backup.example.com",
            BucketName: "",
            KeyPrefix: "store-01",
            AccessKeyId: "ak-test",
            SecretAccessKey: null,
            EncryptionPassphrase: "WrongPassphrase",
            RetentionCount: 7));

        await Assert.ThrowsAsync<BusinessException>(() => cloudBackup.RestoreFromRemoteBackupAsync(upload.RemoteObjectKey));
        var stillIntact = await storeConfig.GetStoreSettingsAsync();
        Assert.Equal("星云旗舰店", stillIntact.Store.StoreName);
    }

    [Fact]
    public void WebDavClient_ParsesPropfindWithAndWithoutLastModifiedHeader()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <D:multistatus xmlns:D="DAV:">
              <D:response>
                <D:href>/nexpos/</D:href>
                <D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
              </D:response>
              <D:response>
                <D:href>/nexpos/NexPOS_Backup_20270101_030000.zip.enc</D:href>
                <D:propstat><D:prop><D:getcontentlength>10240</D:getcontentlength><D:resourcetype/></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
              </D:response>
              <D:response>
                <D:href>/nexpos/NexPOS_Backup_20270102_030000.zip.enc</D:href>
                <D:propstat><D:prop><D:getcontentlength>20480</D:getcontentlength><D:getlastmodified>Sat, 02 Jan 2027 03:00:00 GMT</D:getlastmodified><D:resourcetype/></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
              </D:response>
            </D:multistatus>
            """;

        var items = NexPOS.Infrastructure.Backup.WebDavCloudBackupStorageClient.ParsePropfindResponse(xml);
        Assert.Equal(2, items.Count);
        Assert.Equal("NexPOS_Backup_20270102_030000.zip.enc", items[0].FileName);
        Assert.Equal(20480L, items[0].SizeBytes);
        Assert.Equal("nexpos/NexPOS_Backup_20270101_030000.zip.enc", items[1].ObjectKey);
        Assert.Equal(10240L, items[1].SizeBytes);

        // A-01 回归：WebDAV 端点含子路径（如坚果云 /dav）时必须剥离基路径，防止下载/删除双拼 404
        const string subpathXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <D:multistatus xmlns:D="DAV:">
              <D:response>
                <D:href>https://dav.jianguoyun.com/dav/store-01/NexPOS_Backup_20270103_030000.zip.enc</D:href>
                <D:propstat><D:prop><D:getcontentlength>4096</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
              </D:response>
            </D:multistatus>
            """;
        var subItems = NexPOS.Infrastructure.Backup.WebDavCloudBackupStorageClient.ParsePropfindResponse(
            subpathXml, "https://dav.jianguoyun.com/dav");
        Assert.Single(subItems);
        Assert.Equal("store-01/NexPOS_Backup_20270103_030000.zip.enc", subItems[0].ObjectKey);
    }

    [Fact]
    public async Task BackupArchiveCrypto_V2StreamingHandlesMultiChunkFile()
    {
        Directory.CreateDirectory(_tempRoot);
        var plain = Path.Combine(_tempRoot, "large.bin");
        var enc = Path.Combine(_tempRoot, "large.bin.enc");
        var dec = Path.Combine(_tempRoot, "large.out");

        // 5 MiB（超过 4 MiB 单块，触发多块流式 AES-256-GCM 加密与解密）
        var original = new byte[5 * 1024 * 1024 + 123];
        Random.Shared.NextBytes(original);
        await File.WriteAllBytesAsync(plain, original);

        await BackupArchiveCrypto.EncryptFileAsync(plain, enc, "StreamPass#2027");
        var header = new byte[5];
        await using (var fs = File.OpenRead(enc))
        {
            await fs.ReadExactlyAsync(header);
        }
        Assert.Equal((byte)2, header[4]); // FormatVersion = 2

        await BackupArchiveCrypto.DecryptFileAsync(enc, dec, "StreamPass#2027");
        Assert.Equal(original, await File.ReadAllBytesAsync(dec));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class InMemoryCloudBackupStorageClient : ICloudBackupStorageClient
    {
        private readonly Dictionary<string, (byte[] Bytes, DateTime LastModifiedUtc)> _store = new(StringComparer.Ordinal);

        public void SeedDummy(string key, DateTime lastModifiedUtc)
            => _store[key] = ([0x01, 0x02, 0x03], lastModifiedUtc);

        public Task TestConnectionAsync(CloudBackupConnectionInfo connection, CancellationToken ct = default)
            => Task.CompletedTask;

        public async Task UploadFileAsync(CloudBackupConnectionInfo connection, string objectKey, string localFilePath, CancellationToken ct = default)
        {
            var bytes = await File.ReadAllBytesAsync(localFilePath, ct);
            _store[objectKey] = (bytes, DateTime.UtcNow);
        }

        public Task<IReadOnlyList<CloudBackupRemoteObject>> ListObjectsAsync(CloudBackupConnectionInfo connection, string prefix, CancellationToken ct = default)
        {
            var normalized = string.IsNullOrWhiteSpace(prefix) ? string.Empty : prefix.Trim('/') + "/";
            IReadOnlyList<CloudBackupRemoteObject> list = _store
                .Where(kv => kv.Key.StartsWith(normalized, StringComparison.Ordinal))
                .Select(kv => new CloudBackupRemoteObject(
                    kv.Key,
                    kv.Key.Contains('/') ? kv.Key[(kv.Key.LastIndexOf('/') + 1)..] : kv.Key,
                    kv.Value.Bytes.Length,
                    kv.Value.LastModifiedUtc))
                .OrderByDescending(x => x.LastModifiedUtc)
                .ToList();
            return Task.FromResult(list);
        }

        public async Task DownloadFileAsync(CloudBackupConnectionInfo connection, string objectKey, string destinationFilePath, CancellationToken ct = default)
        {
            if (!_store.TryGetValue(objectKey, out var entry))
            {
                throw new BusinessException(BizErrorCode.BackupVerificationFailed, "远端对象不存在。");
            }

            await File.WriteAllBytesAsync(destinationFilePath, entry.Bytes, ct);
        }

        public Task DeleteObjectAsync(CloudBackupConnectionInfo connection, string objectKey, CancellationToken ct = default)
        {
            _store.Remove(objectKey);
            return Task.CompletedTask;
        }
    }
}
