using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;

namespace NexPOS.Infrastructure.Backup;

/// <summary>
/// 轻量化 WebDAV 客户端（Basic Auth，支持 Cloudflare R2 WebDAV Worker / 坚果云 / 通用 WebDAV）。
/// </summary>
public sealed partial class WebDavCloudBackupStorageClient : ICloudBackupStorageClient, IDisposable
{
    private static readonly HttpMethod PropfindMethod = new("PROPFIND");
    private static readonly HttpMethod MkcolMethod = new("MKCOL");
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public WebDavCloudBackupStorageClient(HttpClient? httpClient = null)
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
        var prefix = NormalizePrefix(connection.KeyPrefix);
        var url = string.IsNullOrEmpty(prefix)
            ? connection.Endpoint.TrimEnd('/') + "/"
            : $"{connection.Endpoint.TrimEnd('/')}/{EncodePath(prefix)}/";

        using var req = CreateRequest(PropfindMethod, url, connection);
        req.Headers.TryAddWithoutValidation("Depth", "1");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "连接 WebDAV 云备份服务失败", ct).ConfigureAwait(false);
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

        // 逐级尝试确保父目录存在（支持多级 KeyPrefix 如 a/b）
        var slashIdx = objectKey.LastIndexOf('/');
        if (slashIdx > 0)
        {
            var segments = objectKey[..slashIdx].Split('/', StringSplitOptions.RemoveEmptyEntries);
            var acc = string.Empty;
            foreach (var seg in segments)
            {
                acc = string.IsNullOrEmpty(acc) ? seg : $"{acc}/{seg}";
                try
                {
                    using var mkReq = CreateRequest(MkcolMethod, BuildObjectUrl(connection.Endpoint, acc), connection);
                    using var _ = await _http.SendAsync(mkReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        await using var stream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentLength = stream.Length;

        using var req = CreateRequest(HttpMethod.Put, BuildObjectUrl(connection.Endpoint, objectKey), connection);
        req.Content = content;

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "上传云端备份失败", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CloudBackupRemoteObject>> ListObjectsAsync(
        CloudBackupConnectionInfo connection,
        string prefix,
        CancellationToken ct = default)
    {
        var normPrefix = NormalizePrefix(prefix);
        var url = string.IsNullOrEmpty(normPrefix)
            ? connection.Endpoint.TrimEnd('/') + "/"
            : $"{connection.Endpoint.TrimEnd('/')}/{EncodePath(normPrefix)}/";

        using var req = CreateRequest(PropfindMethod, url, connection);
        req.Headers.TryAddWithoutValidation("Depth", "1");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "获取云端备份列表失败", ct).ConfigureAwait(false);

        var xmlText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParsePropfindResponse(xmlText, connection.Endpoint);
    }

    public async Task DownloadFileAsync(
        CloudBackupConnectionInfo connection,
        string objectKey,
        string destinationFilePath,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, BuildObjectUrl(connection.Endpoint, objectKey), connection);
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
        using var req = CreateRequest(HttpMethod.Delete, BuildObjectUrl(connection.Endpoint, objectKey), connection);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, "删除云端备份失败", ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<CloudBackupRemoteObject> ParsePropfindResponse(string xmlText, string? endpoint = null)
    {
        var results = new List<CloudBackupRemoteObject>();
        if (string.IsNullOrWhiteSpace(xmlText))
        {
            return results;
        }

        var endpointBasePath = string.Empty;
        if (!string.IsNullOrWhiteSpace(endpoint) && Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var epUri))
        {
            endpointBasePath = Uri.UnescapeDataString(epUri.AbsolutePath).Trim('/');
        }

        var doc = XDocument.Parse(xmlText);
        foreach (var response in doc.Descendants().Where(e => e.Name.LocalName == "response"))
        {
            var href = response.Elements().FirstOrDefault(e => e.Name.LocalName == "href")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(href) || href.EndsWith('/'))
            {
                continue;
            }

            // 先解析绝对 URI 取 AbsolutePath 再解码，防止 %23/%3F 破坏 URI 解析
            string rawPath;
            if (Uri.TryCreate(href, UriKind.Absolute, out var absUri))
            {
                rawPath = Uri.UnescapeDataString(absUri.AbsolutePath);
            }
            else
            {
                rawPath = Uri.UnescapeDataString(href);
            }

            var objectKey = rawPath.TrimStart('/');
            // 剥离 Endpoint 子路径前缀（如坚果云 /dav），避免下载/删除时路径双拼 404
            if (!string.IsNullOrEmpty(endpointBasePath) &&
                objectKey.StartsWith(endpointBasePath + "/", StringComparison.OrdinalIgnoreCase))
            {
                objectKey = objectKey[(endpointBasePath.Length + 1)..];
            }

            if (!objectKey.EndsWith(".zip.enc", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prop = response.Descendants().FirstOrDefault(e => e.Name.LocalName == "prop");
            var sizeRaw = prop?.Elements().FirstOrDefault(e => e.Name.LocalName == "getcontentlength")?.Value;
            var modRaw = prop?.Elements().FirstOrDefault(e => e.Name.LocalName == "getlastmodified")?.Value;

            var size = long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0L;
            var fileName = objectKey.Contains('/') ? objectKey[(objectKey.LastIndexOf('/') + 1)..] : objectKey;

            DateTime lastModifiedUtc;
            if (!string.IsNullOrWhiteSpace(modRaw) &&
                DateTime.TryParse(modRaw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                lastModifiedUtc = parsedDate;
            }
            else if (TryParseTimestampFromFileName(fileName, out var nameTimeUtc))
            {
                lastModifiedUtc = nameTimeUtc;
            }
            else
            {
                lastModifiedUtc = DateTime.UtcNow;
            }

            results.Add(new CloudBackupRemoteObject(objectKey, fileName, size, lastModifiedUtc));
        }

        return results
            .OrderByDescending(x => x.LastModifiedUtc)
            .ThenByDescending(x => x.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool TryParseTimestampFromFileName(string fileName, out DateTime utcTime)
    {
        var match = BackupTimestampRegex().Match(fileName);
        if (match.Success &&
            DateTime.TryParseExact(
                match.Groups[1].Value,
                "yyyyMMdd_HHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var localDt))
        {
            utcTime = localDt.ToUniversalTime();
            return true;
        }

        utcTime = default;
        return false;
    }

    [GeneratedRegex(@"(\d{8}_\d{6})", RegexOptions.CultureInvariant)]
    private static partial Regex BackupTimestampRegex();

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, CloudBackupConnectionInfo connection)
    {
        var req = new HttpRequestMessage(method, url);
        var basicBytes = Encoding.UTF8.GetBytes($"{connection.AccessKeyId}:{connection.SecretAccessKey}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(basicBytes));
        return req;
    }

    private static string BuildObjectUrl(string endpoint, string objectKey)
        => $"{endpoint.TrimEnd('/')}/{EncodePath(objectKey.TrimStart('/'))}";

    private static string NormalizePrefix(string? prefix)
        => (prefix ?? string.Empty).Trim().Trim('/');

    private static string EncodePath(string path)
        => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, string prefixMessage, CancellationToken ct)
    {
        var code = (int)resp.StatusCode;
        if (code is >= 200 and < 300)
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

        var shortBody = body.Length > 200 ? body[..200] : body;
        throw new BusinessException(
            BizErrorCode.BackupVerificationFailed,
            $"{prefixMessage}（HTTP {code}）：{(string.IsNullOrWhiteSpace(shortBody) ? resp.ReasonPhrase : shortBody)}");
    }
}
