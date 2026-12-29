using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NexPOS.Application.CloudSync;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Shared;

namespace NexPOS.Infrastructure.CloudSync;

/// <summary>
/// 基于原生 HttpClient 的 NexPos云同步 HTTPS 发布器（连接超时 10s，请求超时 20s）。
/// </summary>
public sealed class HttpsMemberCloudSyncPublisher : ICloudMemberSyncPublisher, IDisposable
{
    private readonly MemberCloudSyncRequestFactory _requestFactory;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public HttpsMemberCloudSyncPublisher(
        MemberCloudSyncRequestFactory requestFactory,
        HttpClient? httpClient = null)
    {
        _requestFactory = requestFactory;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _ownsClient = true;
        }
    }

    public async Task PublishAsync(CloudMemberSyncConfig config, IReadOnlyList<CloudSyncItem> items, CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return;
        }

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var batch = _requestFactory.BuildBatch(config, items, nowMs);
        using var message = new HttpRequestMessage(HttpMethod.Post, config.Endpoint)
        {
            Content = new StringContent(batch.Body, Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var header in batch.Headers)
        {
            message.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var response = await _httpClient.SendAsync(message, ct).ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new BusinessException(BizErrorCode.UnknownError, $"NexPos云同步接收端返回 HTTP {(int)response.StatusCode}{FormatRemoteError(responseBody)}。");
        }

        _requestFactory.RequireAcceptedCount(responseBody, items.Count);
    }

    public async Task TestConnectionAsync(CloudMemberSyncConfig config, CancellationToken ct = default)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var probe = _requestFactory.BuildConnectionTest(config, nowMs);
        var testEndpoint = MemberCloudSyncRequestFactory.BuildTestEndpoint(config.Endpoint!);

        using var message = new HttpRequestMessage(HttpMethod.Post, testEndpoint)
        {
            Content = new StringContent(probe.Body, Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var header in probe.Headers)
        {
            message.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var response = await _httpClient.SendAsync(message, ct).ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new BusinessException(BizErrorCode.UnknownError, $"NexPos云同步连接测试失败，HTTP {(int)response.StatusCode}{FormatRemoteError(responseBody)}。");
        }

        _requestFactory.RequireConnectionTestOk(responseBody);
    }

    private static string FormatRemoteError(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
            {
                var err = errProp.GetString();
                if (!string.IsNullOrWhiteSpace(err))
                {
                    return $"（{err.Trim()}）";
                }
            }
        }
        catch
        {
            // non-JSON response
        }

        var trimmed = responseBody.Trim();
        return $"（{(trimmed.Length <= 120 ? trimmed : trimmed[..120])}）";
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}
