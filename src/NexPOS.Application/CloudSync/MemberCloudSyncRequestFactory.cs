using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.CloudSync;

/// <summary>
/// 构造 NexPos云同步 HTTPS 请求与 X-NexPOS-* HMAC-SHA256 签名。
/// 严禁序列化明文手机号，仅输出 phoneHmac / phoneLast4Hmac / phoneMasked / nameNormalized。
/// </summary>
public sealed class MemberCloudSyncRequestFactory
{
    public const string BatchPath = "/internal/v1/member-snapshots:batch";
    public const string TestPath = "/internal/v1/member-snapshots:test";

    public const string HeaderTimestamp = "X-NexPOS-Timestamp";
    public const string HeaderNonce = "X-NexPOS-Nonce";
    public const string HeaderBodySha256 = "X-NexPOS-Body-SHA256";
    public const string HeaderSignature = "X-NexPOS-Signature";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public CloudBatchRequest BuildBatch(
        CloudMemberSyncConfig config,
        IReadOnlyList<CloudSyncItem> items,
        long nowEpochMillis,
        string? nonceOverride = null)
    {
        RequireConfigured(config);
        var snapshots = new List<Dictionary<string, object?>>(items.Count);
        foreach (var item in items)
        {
            snapshots.Add(ToWireSnapshot(item, config.SearchHmacSecretBase64!));
        }

        var body = new Dictionary<string, object?>
        {
            ["storeId"] = config.StoreId,
            ["snapshots"] = snapshots
        };

        var json = JsonSerializer.Serialize(body, JsonOptions);
        return SignRequest(config.SigningSecretBase64!, BatchPath, json, nowEpochMillis, nonceOverride);
    }

    public CloudBatchRequest BuildConnectionTest(
        CloudMemberSyncConfig config,
        long nowEpochMillis,
        string? nonceOverride = null)
    {
        RequireConfigured(config);
        var body = new Dictionary<string, object?>
        {
            ["storeId"] = config.StoreId
        };
        var json = JsonSerializer.Serialize(body, JsonOptions);
        return SignRequest(config.SigningSecretBase64!, TestPath, json, nowEpochMillis, nonceOverride);
    }

    public void RequireAcceptedCount(string responseBody, int expectedCount)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("accepted", out var acceptedProp)
                || acceptedProp.ValueKind != JsonValueKind.Number
                || !acceptedProp.TryGetInt32(out var accepted)
                || accepted != expectedCount)
            {
                throw new InvalidOperationException("NexPos云同步确认数量不匹配。");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("NexPos云同步返回无效确认结果。", ex);
        }
    }

    public void RequireConnectionTestOk(string responseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("ok", out var okProp)
                || okProp.ValueKind != JsonValueKind.True)
            {
                throw new InvalidOperationException("NexPos云同步连接测试未返回成功确认。");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("NexPos云同步连接测试返回无效响应。", ex);
        }
    }

    public static string BuildTestEndpoint(string batchEndpoint)
    {
        if (!CloudMemberSyncConfig.IsValidReceiverEndpoint(batchEndpoint))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "NexPos云同步服务地址必须是有效的 HTTPS /internal/v1/member-snapshots:batch 地址。");
        }

        return batchEndpoint.Trim().Replace(BatchPath, TestPath, StringComparison.Ordinal);
    }

    public static void ValidateBase64Secret(string? secretBase64, string fieldDisplayName)
    {
        if (string.IsNullOrWhiteSpace(secretBase64))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{fieldDisplayName}不能为空。");
        }

        try
        {
            var bytes = DecodeBase64Bytes(secretBase64.Trim());
            if (bytes.Length == 0)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, $"{fieldDisplayName}格式无效。");
            }
        }
        catch (BusinessException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"{fieldDisplayName}不是有效的 Base64 密钥。");
        }
    }

    private static Dictionary<string, object?> ToWireSnapshot(CloudSyncItem item, string searchSecretBase64)
    {
        var outbox = item.Outbox;
        var result = new Dictionary<string, object?>
        {
            ["memberId"] = outbox.MemberId.ToString(CultureInfo.InvariantCulture),
            ["version"] = outbox.SnapshotVersion.ToString(CultureInfo.InvariantCulture),
            ["operation"] = outbox.Operation,
            ["sourceUpdatedAt"] = ToEpochMillis(outbox)
        };

        if (!string.Equals(outbox.Operation, CloudMemberSyncOutbox.OpUpsert, StringComparison.Ordinal))
        {
            return result;
        }

        var snapshot = item.Snapshot ?? throw new InvalidOperationException("UPSERT 快照不能为空。");
        var projection = new Dictionary<string, object?>
        {
            ["name"] = snapshot.Name,
            ["nameNormalized"] = NormalizeName(snapshot.Name),
            ["phoneHmac"] = HmacSha256Hex(searchSecretBase64, NormalizePhone(snapshot.Phone)),
            ["phoneLast4Hmac"] = HmacSha256Hex(searchSecretBase64, Last4(snapshot.Phone)),
            ["phoneMasked"] = MaskPhone(snapshot.Phone),
            ["memberType"] = snapshot.Type,
            ["balance"] = snapshot.Balance,
            ["couponBalance"] = snapshot.CouponBalance,
            ["brandLevels"] = snapshot.BrandLevels,
            ["brandLevelDescriptions"] = snapshot.BrandLevelDescriptions,
            ["unusedCoupons"] = snapshot.UnusedCoupons,
            ["quantityRights"] = snapshot.QuantityRights,
            ["amountRights"] = snapshot.AmountRights,
            ["targetPlans"] = snapshot.TargetPlans
        };

        result["snapshot"] = projection;
        return result;
    }

    private static CloudBatchRequest SignRequest(
        string signingSecretBase64,
        string path,
        string json,
        long nowEpochMillis,
        string? nonceOverride)
    {
        var bodyHash = Sha256Hex(json);
        var nonce = string.IsNullOrWhiteSpace(nonceOverride) ? Guid.NewGuid().ToString() : nonceOverride;
        var canonical = $"POST\n{path}\n{nowEpochMillis.ToString(CultureInfo.InvariantCulture)}\n{nonce}\n{bodyHash}";
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HeaderTimestamp] = nowEpochMillis.ToString(CultureInfo.InvariantCulture),
            [HeaderNonce] = nonce,
            [HeaderBodySha256] = bodyHash,
            [HeaderSignature] = HmacSha256Hex(signingSecretBase64, canonical)
        };
        return new CloudBatchRequest(json, headers);
    }

    private static void RequireConfigured(CloudMemberSyncConfig config)
    {
        if (!config.HasCompleteConfiguration())
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "NexPos云同步需要完整配置有效的 HTTPS 服务地址、门店标识、同步密钥与会员检索密钥。");
        }
    }

    private static long ToEpochMillis(CloudMemberSyncOutbox outbox)
    {
        var dt = outbox.UpdateTime == default ? outbox.CreateTime : outbox.UpdateTime;
        var utc = dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        return new DateTimeOffset(utc).ToUnixTimeMilliseconds();
    }

    public static string NormalizeName(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : value.Trim().ToLowerInvariant();

    public static string NormalizePhone(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch >= '0' && ch <= '9')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    public static string Last4(string? value)
    {
        var digits = NormalizePhone(value);
        return digits.Length <= 4 ? digits : digits[^4..];
    }

    public static string? MaskPhone(string? value)
    {
        var digits = NormalizePhone(value);
        return digits.Length < 7 ? null : $"{digits[..3]}****{digits[^4..]}";
    }

    public static string Sha256Hex(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string HmacSha256Hex(string secretBase64, string value)
    {
        try
        {
            var key = DecodeBase64Bytes(secretBase64.Trim());
            using var hmac = new HMACSHA256(key);
            var sig = hmac.ComputeHash(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(sig).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, $"NexPos云同步密钥格式无效：{ex.Message}");
        }
    }

    private static byte[] DecodeBase64Bytes(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        var mod = normalized.Length % 4;
        if (mod > 0)
        {
            normalized += new string('=', 4 - mod);
        }

        return Convert.FromBase64String(normalized);
    }
}
