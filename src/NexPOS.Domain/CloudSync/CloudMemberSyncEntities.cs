namespace NexPOS.Domain.CloudSync;

/// <summary>
/// NexPos云同步本地合并式待发箱：每个会员仅保留一条最新快照状态记录，
/// 连续变更递增 SnapshotVersion 并在原业务事务内原子写入。
/// </summary>
public sealed class CloudMemberSyncOutbox
{
    public const string OpUpsert = "UPSERT";
    public const string OpTombstone = "TOMBSTONE";

    public const string StatusPending = "PENDING";
    public const string StatusProcessing = "PROCESSING";
    public const string StatusFailed = "FAILED";
    public const string StatusSent = "SENT";

    public long Id { get; private set; }
    public long MemberId { get; private set; }
    public string Operation { get; private set; } = OpUpsert;
    public long SnapshotVersion { get; private set; } = 1;
    public string Status { get; private set; } = StatusPending;
    public int RetryCount { get; private set; }
    public DateTime NextRetryAt { get; private set; }
    public DateTime? ProcessingAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? SentAt { get; private set; }
    public DateTime CreateTime { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private CloudMemberSyncOutbox()
    {
    }

    public static CloudMemberSyncOutbox Create(long memberId, string operation, DateTime utcNow)
    {
        if (memberId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(memberId), "会员 ID 必须大于 0。");
        }

        var normalizedOp = NormalizeOperation(operation);
        return new CloudMemberSyncOutbox
        {
            MemberId = memberId,
            Operation = normalizedOp,
            SnapshotVersion = 1,
            Status = StatusPending,
            RetryCount = 0,
            NextRetryAt = utcNow,
            ProcessingAt = null,
            LastError = null,
            SentAt = null,
            CreateTime = utcNow,
            UpdateTime = utcNow
        };
    }

    public void MarkLatest(string operation, DateTime utcNow)
    {
        Operation = NormalizeOperation(operation);
        SnapshotVersion += 1;
        Status = StatusPending;
        RetryCount = 0;
        NextRetryAt = utcNow;
        ProcessingAt = null;
        SentAt = null;
        LastError = null;
        UpdateTime = utcNow;
    }

    public bool TryClaim(DateTime utcNow)
    {
        if (Status != StatusPending && Status != StatusFailed)
        {
            return false;
        }

        Status = StatusProcessing;
        ProcessingAt = utcNow;
        UpdateTime = utcNow;
        return true;
    }

    public void Acknowledge(DateTime utcNow)
    {
        Status = StatusSent;
        SentAt = utcNow;
        LastError = null;
        ProcessingAt = null;
        UpdateTime = utcNow;
    }

    public void Fail(string? error, DateTime utcNow)
    {
        RetryCount += 1;
        var shift = Math.Min(RetryCount - 1, 6);
        var delaySeconds = Math.Min(3600L, 30L * (1L << shift));
        Status = StatusFailed;
        NextRetryAt = utcNow.AddSeconds(delaySeconds);
        ProcessingAt = null;
        LastError = TrimError(error);
        UpdateTime = utcNow;
    }

    public void RecoverFromExpiredProcessing(DateTime utcNow)
    {
        Status = StatusFailed;
        NextRetryAt = utcNow;
        ProcessingAt = null;
        LastError = "同步进程中断，已自动恢复重试";
        UpdateTime = utcNow;
    }

    private static string NormalizeOperation(string operation) =>
        string.Equals(operation, OpTombstone, StringComparison.OrdinalIgnoreCase)
            ? OpTombstone
            : OpUpsert;

    private static string? TrimError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Length <= 500 ? value : value[..500];
    }
}

/// <summary>
/// NexPos云同步首次全量回填 / 重新同步检查点（单店单行 id=1）。
/// </summary>
public sealed class CloudMemberSyncBootstrap
{
    public const long SingletonId = 1L;
    public const string StatusPending = "PENDING";
    public const string StatusRepairing = "REPAIRING";
    public const string StatusCompleted = "COMPLETED";

    public long Id { get; private set; } = SingletonId;
    public string Status { get; private set; } = StatusPending;
    public long CursorMemberId { get; private set; }
    public long TotalEnqueued { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public DateTime UpdateTime { get; private set; }

    private CloudMemberSyncBootstrap()
    {
    }

    public static CloudMemberSyncBootstrap CreateInitial(DateTime utcNow) => new()
    {
        Id = SingletonId,
        Status = StatusPending,
        CursorMemberId = 0,
        TotalEnqueued = 0,
        StartedAt = utcNow,
        CompletedAt = null,
        UpdateTime = utcNow
    };

    public void Advance(long cursorMemberId, long enqueuedCount, string nextStatus, DateTime utcNow)
    {
        CursorMemberId = cursorMemberId;
        TotalEnqueued += enqueuedCount;
        Status = nextStatus;
        CompletedAt = nextStatus == StatusCompleted ? utcNow : null;
        UpdateTime = utcNow;
    }

    public void BeginRepair(DateTime utcNow)
    {
        Status = StatusRepairing;
        CursorMemberId = 0;
        TotalEnqueued = 0;
        StartedAt = utcNow;
        CompletedAt = null;
        UpdateTime = utcNow;
    }
}

/// <summary>
/// NexPos云同步本机配置（单店单行 id=1，仅保存于本机 SQLite，不随同步上传）。
/// </summary>
public sealed class CloudMemberSyncConfig
{
    public const long SingletonId = 1L;
    public const string DefaultStoreId = "store-01";
    public const int DefaultBackfillBatchSize = 500;

    public long Id { get; private set; } = SingletonId;
    public bool Enabled { get; private set; }
    public string? Endpoint { get; private set; }
    public string StoreId { get; private set; } = DefaultStoreId;
    public string? SigningSecretBase64 { get; private set; }
    public string? SearchHmacSecretBase64 { get; private set; }
    public int InitialBackfillBatchSize { get; private set; } = DefaultBackfillBatchSize;
    public DateTime UpdateTime { get; private set; }

    private CloudMemberSyncConfig()
    {
    }

    public static CloudMemberSyncConfig CreateDefault(DateTime utcNow) => new()
    {
        Id = SingletonId,
        Enabled = false,
        Endpoint = null,
        StoreId = DefaultStoreId,
        SigningSecretBase64 = null,
        SearchHmacSecretBase64 = null,
        InitialBackfillBatchSize = DefaultBackfillBatchSize,
        UpdateTime = utcNow
    };

    public void Update(
        string? endpoint,
        string? storeId,
        string? signingSecretBase64,
        string? searchHmacSecretBase64,
        bool enabled,
        DateTime utcNow)
    {
        Endpoint = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim();
        StoreId = string.IsNullOrWhiteSpace(storeId) ? DefaultStoreId : storeId.Trim();
        if (!string.IsNullOrWhiteSpace(signingSecretBase64))
        {
            SigningSecretBase64 = signingSecretBase64.Trim();
        }

        if (!string.IsNullOrWhiteSpace(searchHmacSecretBase64))
        {
            SearchHmacSecretBase64 = searchHmacSecretBase64.Trim();
        }

        Enabled = enabled;
        UpdateTime = utcNow;
    }

    public bool HasCompleteConfiguration()
    {
        if (string.IsNullOrWhiteSpace(Endpoint)
            || string.IsNullOrWhiteSpace(StoreId)
            || string.IsNullOrWhiteSpace(SigningSecretBase64)
            || string.IsNullOrWhiteSpace(SearchHmacSecretBase64))
        {
            return false;
        }

        return IsValidReceiverEndpoint(Endpoint);
    }

    public static bool IsValidReceiverEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
               && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
               && !string.IsNullOrWhiteSpace(uri.Host)
               && string.Equals(uri.AbsolutePath, "/internal/v1/member-snapshots:batch", StringComparison.Ordinal);
    }
}
