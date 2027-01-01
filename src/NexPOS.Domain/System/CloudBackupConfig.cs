using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// Cloudflare R2 / S3 兼容加密全库云备份配置（单店唯一配置行，D-046）。
/// </summary>
public sealed class CloudBackupConfig
{
    public const string ProtocolWebDav = "WEBDAV";
    public const string ProtocolS3 = "S3";
    public const int DefaultRetentionCount = 30;
    public const int MinRetentionCount = 7;
    public const int MaxRetentionCount = 365;

    private CloudBackupConfig()
    {
    }

    public long Id { get; private set; }
    public bool Enabled { get; private set; }
    public string Protocol { get; private set; } = ProtocolWebDav;
    public string Endpoint { get; private set; } = string.Empty;
    public string BucketName { get; private set; } = string.Empty;
    public string KeyPrefix { get; private set; } = "store-01";
    public string AccessKeyId { get; private set; } = string.Empty;
    public string SecretAccessKey { get; private set; } = string.Empty;
    public string EncryptionPassphrase { get; private set; } = string.Empty;
    public int RetentionCount { get; private set; } = DefaultRetentionCount;
    public DateTime? LastSuccessAtUtc { get; private set; }
    public string? LastUploadedFileName { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static CloudBackupConfig CreateDefault(DateTime utcNow)
        => new()
        {
            Enabled = false,
            Protocol = ProtocolWebDav,
            Endpoint = string.Empty,
            BucketName = string.Empty,
            KeyPrefix = "nexpos",
            AccessKeyId = string.Empty,
            SecretAccessKey = string.Empty,
            EncryptionPassphrase = string.Empty,
            RetentionCount = DefaultRetentionCount,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow
        };

    public void Update(
        bool enabled,
        string? protocol,
        string? endpoint,
        string? bucketName,
        string? keyPrefix,
        string? accessKeyId,
        string? secretAccessKey,
        string? encryptionPassphrase,
        int retentionCount,
        DateTime utcNow)
    {
        var normalizedProtocol = NormalizeProtocol(protocol);
        if (retentionCount is < MinRetentionCount or > MaxRetentionCount)
        {
            throw new BusinessException(
                BizErrorCode.ValidationFailed,
                $"云端保留份数必须在 {MinRetentionCount} 到 {MaxRetentionCount} 之间。");
        }

        var normalizedEndpoint = (endpoint ?? string.Empty).Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(normalizedEndpoint))
        {
            if (!Uri.TryCreate(normalizedEndpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                throw new BusinessException(
                    BizErrorCode.ValidationFailed,
                    "存储服务地址格式无效，请填写以 https:// 开头的有效地址。");
            }
        }

        var normalizedBucket = (bucketName ?? string.Empty).Trim();
        var normalizedPrefix = NormalizePrefix(keyPrefix);
        var normalizedAccessKey = (accessKeyId ?? string.Empty).Trim();

        Protocol = normalizedProtocol;
        Endpoint = normalizedEndpoint;
        BucketName = normalizedBucket;
        KeyPrefix = normalizedPrefix;
        AccessKeyId = normalizedAccessKey;
        RetentionCount = retentionCount;

        if (!string.IsNullOrWhiteSpace(secretAccessKey))
        {
            SecretAccessKey = secretAccessKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(encryptionPassphrase))
        {
            EncryptionPassphrase = encryptionPassphrase.Trim();
        }

        Enabled = enabled;
        UpdatedAtUtc = utcNow;
    }

    public bool HasCompleteConnection()
        => !string.IsNullOrWhiteSpace(Endpoint)
           && (string.Equals(Protocol, ProtocolWebDav, StringComparison.OrdinalIgnoreCase)
               || !string.IsNullOrWhiteSpace(BucketName))
           && !string.IsNullOrWhiteSpace(AccessKeyId)
           && !string.IsNullOrWhiteSpace(SecretAccessKey);

    public static string NormalizeProtocol(string? raw)
        => string.Equals(raw?.Trim(), ProtocolS3, StringComparison.OrdinalIgnoreCase)
            ? ProtocolS3
            : ProtocolWebDav;

    public bool HasCompleteConfiguration()
        => HasCompleteConnection()
           && !string.IsNullOrWhiteSpace(EncryptionPassphrase);

    public void RecordSuccess(string uploadedFileName, DateTime utcNow)
    {
        LastSuccessAtUtc = utcNow;
        LastUploadedFileName = uploadedFileName;
        LastError = null;
        UpdatedAtUtc = utcNow;
    }

    public void RecordFailure(string errorMessage, DateTime utcNow)
    {
        LastError = errorMessage.Length > 500 ? errorMessage[..500] : errorMessage;
        UpdatedAtUtc = utcNow;
    }

    public static string NormalizePrefix(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim().Trim('/');
        return string.IsNullOrWhiteSpace(trimmed) ? "store-01" : trimmed;
    }
}
