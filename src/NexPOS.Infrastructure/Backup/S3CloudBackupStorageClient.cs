using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;

namespace NexPOS.Infrastructure.Backup;

/// <summary>
/// 零第三方 SDK 依赖的 S3 兼容对象存储客户端（AWS Signature Version 4，支持 Cloudflare R2 / OSS / COS / MinIO）。
/// </summary>
public sealed class S3CloudBackupStorageClient : ICloudBackupStorageClient, IDisposable
{
    private const string Region = "auto";
    private const string Service = "s3";
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public S3CloudBackupStorageClient(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _http = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }

    public async Task TestConnectionAsync(CloudBackupConnectionInfo connection, CancellationToken ct = default)
    {
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["list-type"] = "2",
            ["max-keys"] = "1"
        };
        if (!string.IsNullOrWhiteSpace(connection.KeyPrefix))
        {
            query["prefix"] = NormalizePrefixWithSlash(connection.KeyPrefix);
        }

        using var req = BuildSignedRequest(HttpMethod.Get, connection, objectKey: null, query, payloadHash: Sha256HexEmpty);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "连接云端存储失败", ct).ConfigureAwait(false);
    }

    public async Task UploadFileAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        string localFilePath,
        CancellationToken ct = default)
    {
        if (!File.Exists(localFilePath))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "待上传的加密备份文件不存在。");
        }

        var payloadHash = await ComputeFileSha256HexAsync(localFilePath, ct).ConfigureAwait(false);
        await using var stream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentLength = stream.Length;

        using var req = BuildSignedRequest(HttpMethod.Put, connection, objectKey, query: null, payloadHash: payloadHash);
        req.Content = content;

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "上传云端备份失败", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CloudBackupRemoteObject>> ListObjectsAsync(
        CloudBackupConnectionInfo connection,
        string prefix,
        CancellationToken ct = default)
    {
        var results = new List<CloudBackupRemoteObject>();
        string? continuationToken = null;
        var normalizedPrefix = NormalizePrefixWithSlash(prefix);

        do
        {
            var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["list-type"] = "2",
                ["prefix"] = normalizedPrefix
            };
            if (!string.IsNullOrWhiteSpace(continuationToken))
            {
                query["continuation-token"] = continuationToken;
            }

            using var req = BuildSignedRequest(HttpMethod.Get, connection, objectKey: null, query, payloadHash: Sha256HexEmpty);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(resp, "获取云端备份列表失败", ct).ConfigureAwait(false);

            var xmlText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var doc = XDocument.Parse(xmlText);
            var ns = doc.Root?.GetDefaultNamespace() ?? XNamespace.None;

            foreach (var item in doc.Descendants(ns + "Contents"))
            {
                var key = item.Element(ns + "Key")?.Value;
                if (string.IsNullOrWhiteSpace(key) || !key.EndsWith(".zip.enc", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var sizeRaw = item.Element(ns + "Size")?.Value;
                var modifiedRaw = item.Element(ns + "LastModified")?.Value;
                var size = long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0L;
                var modified = DateTime.TryParse(
                    modifiedRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out var dt)
                    ? dt
                    : DateTime.UtcNow;

                var fileName = key.Contains('/') ? key[(key.LastIndexOf('/') + 1)..] : key;
                results.Add(new CloudBackupRemoteObject(key, fileName, size, modified));
            }

            var isTruncated = string.Equals(
                doc.Root?.Element(ns + "IsTruncated")?.Value,
                "true",
                StringComparison.OrdinalIgnoreCase);
            continuationToken = isTruncated
                ? doc.Root?.Element(ns + "NextContinuationToken")?.Value
                : null;
        }
        while (!string.IsNullOrWhiteSpace(continuationToken));

        return results
            .OrderByDescending(x => x.LastModifiedUtc)
            .ThenByDescending(x => x.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task DownloadFileAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        string destinationFilePath,
        CancellationToken ct = default)
    {
        using var req = BuildSignedRequest(HttpMethod.Get, connection, objectKey, query: null, payloadHash: Sha256HexEmpty);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "下载云端备份失败", ct).ConfigureAwait(false);

        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var source = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(destinationFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(target, ct).ConfigureAwait(false);
        await target.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteObjectAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        CancellationToken ct = default)
    {
        using var req = BuildSignedRequest(HttpMethod.Delete, connection, objectKey, query: null, payloadHash: Sha256HexEmpty);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "删除云端备份失败", ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage BuildSignedRequest(
        HttpMethod method,
        CloudBackupConnectionInfo connection,
        string? objectKey,
        SortedDictionary<string, string>? query,
        string payloadHash)
    {
        var baseUri = new Uri(connection.Endpoint.TrimEnd('/') + "/");
        var encodedBucket = EncodePathSegment(connection.BucketName.Trim());
        var canonicalUri = string.IsNullOrWhiteSpace(objectKey)
            ? $"/{encodedBucket}"
            : $"/{encodedBucket}/{EncodeObjectKey(objectKey)}";

        var canonicalQuery = query is { Count: > 0 }
            ? string.Join("&", query.Select(kv => $"{AwsUrlEncode(kv.Key)}={AwsUrlEncode(kv.Value)}"))
            : string.Empty;

        var fullUriBuilder = new UriBuilder(baseUri)
        {
            Path = canonicalUri,
            Query = canonicalQuery
        };

        var utcNow = DateTime.UtcNow;
        var amzDate = utcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var dateStamp = utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var hostHeader = baseUri.IsDefaultPort ? baseUri.Host : $"{baseUri.Host}:{baseUri.Port}";

        var canonicalHeaders = $"host:{hostHeader}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";

        var canonicalRequest = string.Join("\n",
            method.Method,
            canonicalUri,
            canonicalQuery,
            canonicalHeaders,
            signedHeaders,
            payloadHash);

        var credentialScope = $"{dateStamp}/{Region}/{Service}/aws4_request";
        var stringToSign = string.Join("\n",
            "AWS4-HMAC-SHA256",
            amzDate,
            credentialScope,
            Sha256Hex(canonicalRequest));

        var signingKey = GetSignatureKey(connection.SecretAccessKey, dateStamp, Region, Service);
        var signature = ToHexLower(HmacSha256(signingKey, stringToSign));

        var authHeader =
            $"AWS4-HMAC-SHA256 Credential={connection.AccessKeyId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";

        var request = new HttpRequestMessage(method, fullUriBuilder.Uri);
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation("Authorization", authHeader);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, string prefixMessage, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
        {
            return;
        }

        var body = string.Empty;
        try
        {
            body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
        }

        var shortBody = body.Length > 240 ? body[..240] : body;
        throw new BusinessException(
            BizErrorCode.BackupVerificationFailed,
            $"{prefixMessage}（HTTP {(int)resp.StatusCode}）：{(string.IsNullOrWhiteSpace(shortBody) ? resp.ReasonPhrase : shortBody)}");
    }

    private static string NormalizePrefixWithSlash(string? prefix)
    {
        var trimmed = (prefix ?? string.Empty).Trim().Trim('/');
        return string.IsNullOrWhiteSpace(trimmed) ? string.Empty : trimmed + "/";
    }

    private static string EncodeObjectKey(string key)
        => string.Join("/", key.TrimStart('/').Split('/').Select(EncodePathSegment));

    private static string EncodePathSegment(string segment)
        => AwsUrlEncode(segment);

    private static string AwsUrlEncode(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                c == '-' || c == '_' || c == '.' || c == '~')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    private static readonly string Sha256HexEmpty = Sha256Hex(string.Empty);

    private static string Sha256Hex(string text)
        => ToHexLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static async Task<string> ComputeFileSha256HexAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return ToHexLower(hash);
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static byte[] GetSignatureKey(string secretKey, string dateStamp, string regionName, string serviceName)
    {
        var kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secretKey), dateStamp);
        var kRegion = HmacSha256(kDate, regionName);
        var kService = HmacSha256(kRegion, serviceName);
        return HmacSha256(kService, "aws4_request");
    }

    private static string ToHexLower(byte[] bytes)
        => Convert.ToHexString(bytes).ToLowerInvariant();
}
