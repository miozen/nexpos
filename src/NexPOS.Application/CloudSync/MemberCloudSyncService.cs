using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.CloudSync;

/// <summary>
/// NexPos云同步核心应用服务：
/// - 负责本机配置管理、安全显隐密钥、连接测试、状态投影、首次回填/全量重推及 Outbox 调度分发。
/// - 写 SQLite 均经 IWriteCoordinator；HTTPS 发布绝不持有 SQLite 写锁或业务事务。
/// </summary>
public sealed class MemberCloudSyncService : IDisposable
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly MemberCloudSnapshotAssembler _snapshotAssembler;
    private readonly ICloudMemberSyncPublisher _publisher;
    private readonly ILogger<MemberCloudSyncService> _logger;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);

    public void Dispose() => _dispatchGate.Dispose();

    public MemberCloudSyncService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        MemberCloudSnapshotAssembler snapshotAssembler,
        ICloudMemberSyncPublisher publisher,
        ILogger<MemberCloudSyncService> logger,
        Func<DateTime>? utcNowProvider = null)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _snapshotAssembler = snapshotAssembler;
        _publisher = publisher;
        _logger = logger;
        _utcNow = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    public async Task<MemberCloudSyncStatusView> GetStatusAsync(CancellationToken ct = default)
    {
        RequireViewPermission();
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var config = await session.FindCloudSyncConfigAsync(ct) ?? CloudMemberSyncConfig.CreateDefault(_utcNow());
        var bootstrap = await session.FindCloudSyncBootstrapAsync(ct);

        var pending = await session.CountCloudSyncOutboxByStatusAsync(CloudMemberSyncOutbox.StatusPending, ct);
        var failed = await session.CountCloudSyncOutboxByStatusAsync(CloudMemberSyncOutbox.StatusFailed, ct);
        var processing = await session.CountCloudSyncOutboxByStatusAsync(CloudMemberSyncOutbox.StatusProcessing, ct);
        var sent = await session.CountCloudSyncOutboxByStatusAsync(CloudMemberSyncOutbox.StatusSent, ct);
        var lastSentAt = await session.FindLastCloudSyncSentAtAsync(ct);

        return new MemberCloudSyncStatusView(
            Enabled: config.Enabled,
            ConfigurationComplete: config.HasCompleteConfiguration(),
            StoreId: config.StoreId,
            Pending: pending,
            Failed: failed,
            Processing: processing,
            Sent: sent,
            BootstrapStatus: bootstrap?.Status ?? "NOT_STARTED",
            BootstrapCursorMemberId: bootstrap?.CursorMemberId,
            BootstrapTotalEnqueued: bootstrap?.TotalEnqueued,
            BootstrapCompletedAtUtc: bootstrap?.CompletedAt,
            LastSentAtUtc: lastSentAt);
    }

    public async Task<List<MemberCloudSyncLogItemView>> ListSyncLogsAsync(
        string? statusFilter = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        var page = await QuerySyncLogsAsync(keyword: null, statusFilter: statusFilter, page: 1, pageSize: limit, ct: ct);
        return page.Items.ToList();
    }

    public async Task<MemberCloudSyncLogPageView> QuerySyncLogsAsync(
        string? keyword = null,
        string? statusFilter = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        RequireViewPermission();
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var (rows, total) = await session.QueryCloudSyncOutboxesPageAsync(statusFilter, keyword, safePage, safeSize, ct);
        if (rows.Count == 0)
        {
            return new MemberCloudSyncLogPageView([], total, safePage, safeSize);
        }

        var memberIds = rows.Select(x => x.MemberId).Distinct().ToList();
        var members = await session.FindMembersByIdsAsync(memberIds, ct);
        var memberMap = members.ToDictionary(x => x.Id);

        var result = new List<MemberCloudSyncLogItemView>(rows.Count);
        foreach (var row in rows)
        {
            memberMap.TryGetValue(row.MemberId, out var member);
            var memberName = !string.IsNullOrWhiteSpace(member?.Name)
                ? member!.Name
                : $"会员#{row.MemberId}";
            var phoneMasked = MemberCloudSyncRequestFactory.MaskPhone(member?.Phone) ?? "—";
            var opLabel = string.Equals(row.Operation, CloudMemberSyncOutbox.OpTombstone, StringComparison.Ordinal)
                ? "删除"
                : "更新";
            var statusLabel = row.Status switch
            {
                CloudMemberSyncOutbox.StatusSent => "已同步",
                CloudMemberSyncOutbox.StatusFailed => "同步失败",
                CloudMemberSyncOutbox.StatusProcessing => "正在同步",
                _ => "等待同步"
            };
            var displayUtc = row.SentAt ?? row.UpdateTime;
            var localDt = displayUtc.Kind == DateTimeKind.Utc
                ? displayUtc.ToLocalTime()
                : DateTime.SpecifyKind(displayUtc, DateTimeKind.Utc).ToLocalTime();

            var detail = !string.IsNullOrWhiteSpace(row.LastError)
                ? row.LastError!
                : row.Status == CloudMemberSyncOutbox.StatusFailed
                    ? "等待自动重试"
                    : "—";

            result.Add(new MemberCloudSyncLogItemView(
                MemberId: row.MemberId,
                MemberName: memberName,
                PhoneMasked: phoneMasked,
                Operation: row.Operation,
                OperationLabel: opLabel,
                SnapshotVersion: row.SnapshotVersion,
                VersionLabel: $"v{row.SnapshotVersion}",
                Status: row.Status,
                StatusLabel: statusLabel,
                RetryCount: row.RetryCount,
                TimeText: localDt.ToString("yyyy-MM-dd HH:mm:ss"),
                DetailText: detail));
        }

        return new MemberCloudSyncLogPageView(result, total, safePage, safeSize);
    }

    public async Task<MemberCloudSyncConfigView> GetConfigAsync(CancellationToken ct = default)
    {
        RequireViewPermission();
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var config = await session.FindCloudSyncConfigAsync(ct) ?? CloudMemberSyncConfig.CreateDefault(_utcNow());
        return ToConfigView(config);
    }

    public async Task<MemberCloudSyncSecretReveal> RevealSecretsAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        var config = await session.FindCloudSyncConfigAsync(ct);
        return new MemberCloudSyncSecretReveal(
            SigningSecretBase64: config?.SigningSecretBase64,
            SearchHmacSecretBase64: config?.SearchHmacSecretBase64);
    }

    public async Task<MemberCloudSyncConfigView> SaveConfigAsync(SaveMemberCloudSyncConfigRequest request, CancellationToken ct = default)
    {
        RequireManagePermission();
        ArgumentNullException.ThrowIfNull(request);

        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            var config = await session.FindCloudSyncConfigAsync(token);
            if (config is null)
            {
                config = CloudMemberSyncConfig.CreateDefault(now);
                await session.AddCloudSyncConfigAsync(config, token);
            }

            if (!string.IsNullOrWhiteSpace(request.SigningSecretBase64))
            {
                MemberCloudSyncRequestFactory.ValidateBase64Secret(request.SigningSecretBase64, "同步密钥");
            }

            if (!string.IsNullOrWhiteSpace(request.SearchHmacSecretBase64))
            {
                MemberCloudSyncRequestFactory.ValidateBase64Secret(request.SearchHmacSecretBase64, "会员检索密钥");
            }

            config.Update(
                endpoint: request.Endpoint,
                storeId: request.StoreId,
                signingSecretBase64: request.SigningSecretBase64,
                searchHmacSecretBase64: request.SearchHmacSecretBase64,
                enabled: request.Enabled,
                utcNow: now);

            if (config.Enabled && !config.HasCompleteConfiguration())
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "启用NexPos云同步前，请填写有效的 HTTPS 服务地址、门店标识和两个密钥。");
            }

            await session.SaveChangesAsync(token);
            return ToConfigView(config);
        }, ct);
    }

    public async Task TestConnectionAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        CloudMemberSyncConfig config;
        await using (var session = await _sessionFactory.CreateSessionAsync(ct))
        {
            config = await session.FindCloudSyncConfigAsync(ct) ?? CloudMemberSyncConfig.CreateDefault(_utcNow());
        }

        if (!config.HasCompleteConfiguration())
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "NexPos云同步配置尚未完成，请先保存有效的 HTTPS 服务地址、门店标识和两个密钥。");
        }

        await _publisher.TestConnectionAsync(config, ct);
    }

    public async Task BeginRepairAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            var bootstrap = await session.FindCloudSyncBootstrapAsync(token);
            if (bootstrap is null)
            {
                bootstrap = CloudMemberSyncBootstrap.CreateInitial(now);
                bootstrap.BeginRepair(now);
                await session.AddCloudSyncBootstrapAsync(bootstrap, token);
            }
            else
            {
                bootstrap.BeginRepair(now);
            }

            await session.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<int> DispatchNowAsync(CancellationToken ct = default)
    {
        RequireManagePermission();
        return await DispatchCoreAsync(ct);
    }

    /// <summary>
    /// 供后台周期调度器调用（无 UI 登录态依赖），仅在 enabled=true 且配置完整时运行。
    /// </summary>
    public Task<int> DispatchBackgroundAsync(CancellationToken ct = default)
        => DispatchCoreAsync(ct);

    private async Task<int> DispatchCoreAsync(CancellationToken ct)
    {
        if (!await _dispatchGate.WaitAsync(0, ct))
        {
            return 0;
        }

        try
        {
            CloudMemberSyncConfig config;
            await using (var session = await _sessionFactory.CreateSessionAsync(ct))
            {
                config = await session.FindCloudSyncConfigAsync(ct) ?? CloudMemberSyncConfig.CreateDefault(_utcNow());
            }

            if (!config.Enabled || !config.HasCompleteConfiguration())
            {
                return 0;
            }

            var recovered = await RecoverExpiredProcessingAsync(ct);
            if (recovered > 0)
            {
                _logger.LogWarning("NexPos云同步恢复了中断的待发送任务，Count={Count}。", recovered);
            }

            var backfilled = await EnqueueNextBackfillChunkAsync(config.InitialBackfillBatchSize, ct);
            if (backfilled > 0)
            {
                _logger.LogInformation("NexPos云同步会员回填已入待发箱，Count={Count}。", backfilled);
            }

            var claimed = await ClaimDueBatchAsync(50, ct);
            if (claimed.Count == 0)
            {
                return 0;
            }

            var items = new List<CloudSyncItem>(claimed.Count);
            await using (var session = await _sessionFactory.CreateSessionAsync(ct))
            {
                var upsertMemberIds = claimed
                    .Where(x => string.Equals(x.Operation, CloudMemberSyncOutbox.OpUpsert, StringComparison.Ordinal))
                    .Select(x => x.MemberId)
                    .Distinct()
                    .ToList();
                var snapshotMap = await _snapshotAssembler.AssembleBatchAsync(session, upsertMemberIds, ct);

                foreach (var outbox in claimed)
                {
                    MemberCloudSnapshot? snapshot = null;
                    var publishOutbox = outbox;
                    if (string.Equals(outbox.Operation, CloudMemberSyncOutbox.OpUpsert, StringComparison.Ordinal))
                    {
                        snapshotMap.TryGetValue(outbox.MemberId, out snapshot);
                        if (snapshot is null)
                        {
                            // STAB-11: 会员记录物理不存在时退化为 TOMBSTONE，但绝不修改原 claimed 实体的 SnapshotVersion，
                            // 否则 AcknowledgeBatchAsync 的版本比对将永远不匹配并陷入 5 分钟永久死循环！
                            publishOutbox = CloudMemberSyncOutbox.Create(outbox.MemberId, CloudMemberSyncOutbox.OpTombstone, _utcNow());
                        }
                    }

                    items.Add(new CloudSyncItem(publishOutbox, snapshot));
                }
            }

            try
            {
                await _publisher.PublishAsync(config, items, ct);
                await AcknowledgeBatchAsync(claimed, CancellationToken.None);
                return claimed.Count;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "NexPos云同步批次发布失败，Count={Count}。", claimed.Count);
                // STAB-11: 必须用 CancellationToken.None 释放 PROCESSING 状态，避免关机取消令牌把批次锁死 5 分钟
                await FailBatchAsync(claimed, ex.Message, CancellationToken.None);
                throw;
            }
        }
        finally
        {
            _dispatchGate.Release();
        }
    }

    private async Task<int> RecoverExpiredProcessingAsync(CancellationToken ct)
    {
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            var expired = await session.ListExpiredProcessingCloudSyncOutboxesAsync(now.AddMinutes(-5), token);
            if (expired.Count == 0)
            {
                return 0;
            }

            foreach (var item in expired)
            {
                item.RecoverFromExpiredProcessing(now);
            }

            await session.SaveChangesAsync(token);
            return expired.Count;
        }, ct);
    }

    private async Task<int> EnqueueNextBackfillChunkAsync(int batchSize, CancellationToken ct)
    {
        var limit = Math.Clamp(batchSize, 1, 1000);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            var bootstrap = await session.FindCloudSyncBootstrapAsync(token);
            if (bootstrap is null)
            {
                bootstrap = CloudMemberSyncBootstrap.CreateInitial(now);
                await session.AddCloudSyncBootstrapAsync(bootstrap, token);
                await session.SaveChangesAsync(token);
            }

            if (bootstrap.Status == CloudMemberSyncBootstrap.StatusCompleted)
            {
                return 0;
            }

            var repairing = bootstrap.Status == CloudMemberSyncBootstrap.StatusRepairing;
            var members = await session.ListMembersForCloudSyncChunkAsync(bootstrap.CursorMemberId, includeDeleted: repairing, limit, token);
            if (members.Count == 0)
            {
                bootstrap.Advance(bootstrap.CursorMemberId, 0, CloudMemberSyncBootstrap.StatusCompleted, now);
                await session.SaveChangesAsync(token);
                return 0;
            }

            foreach (var member in members)
            {
                var op = repairing && member.Deleted
                    ? CloudMemberSyncOutbox.OpTombstone
                    : CloudMemberSyncOutbox.OpUpsert;
                await session.MarkCloudSyncOutboxAsync(member.Id, op, now, token);
            }

            var cursor = members[^1].Id;
            var nextStatus = members.Count < limit
                ? CloudMemberSyncBootstrap.StatusCompleted
                : (repairing ? CloudMemberSyncBootstrap.StatusRepairing : CloudMemberSyncBootstrap.StatusPending);
            bootstrap.Advance(cursor, members.Count, nextStatus, now);
            await session.SaveChangesAsync(token);
            return members.Count;
        }, ct);
    }

    private async Task<List<CloudMemberSyncOutbox>> ClaimDueBatchAsync(int requestedLimit, CancellationToken ct)
    {
        var limit = Math.Clamp(requestedLimit, 1, 100);
        return await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            var candidates = await session.ListDueCloudSyncOutboxesAsync(now, limit, token);
            var claimed = new List<CloudMemberSyncOutbox>(candidates.Count);
            foreach (var item in candidates)
            {
                if (item.TryClaim(now))
                {
                    claimed.Add(item);
                }
            }

            if (claimed.Count > 0)
            {
                await session.SaveChangesAsync(token);
            }

            return claimed;
        }, ct);
    }

    private async Task AcknowledgeBatchAsync(IReadOnlyList<CloudMemberSyncOutbox> claimed, CancellationToken ct)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            foreach (var snapshot in claimed)
            {
                var current = await session.FindCloudSyncOutboxByIdAsync(snapshot.Id, token);
                if (current is not null
                    && current.SnapshotVersion == snapshot.SnapshotVersion
                    && current.Status == CloudMemberSyncOutbox.StatusProcessing)
                {
                    current.Acknowledge(now);
                }
            }

            await session.SaveChangesAsync(token);
        }, ct);
    }

    private async Task FailBatchAsync(IReadOnlyList<CloudMemberSyncOutbox> claimed, string? error, CancellationToken ct)
    {
        await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            var now = _utcNow();
            foreach (var snapshot in claimed)
            {
                var current = await session.FindCloudSyncOutboxByIdAsync(snapshot.Id, token);
                if (current is not null
                    && current.SnapshotVersion == snapshot.SnapshotVersion
                    && current.Status == CloudMemberSyncOutbox.StatusProcessing)
                {
                    current.Fail(error, now);
                }
            }

            await session.SaveChangesAsync(token);
        }, ct);
    }

    private void RequireViewPermission()
    {
        if (!_currentUser.IsAuthenticated)
        {
            throw new BusinessException(BizErrorCode.AuthenticationFailed, "请先登录系统。");
        }

        if (!_currentUser.HasPermission(PermissionCatalog.StoreView)
            && !_currentUser.HasPermission(PermissionCatalog.StoreEdit))
        {
            throw new BusinessException(BizErrorCode.Forbidden, "当前账号无权查看NexPos云同步状态。");
        }
    }

    private void RequireManagePermission()
    {
        if (!_currentUser.IsAuthenticated)
        {
            throw new BusinessException(BizErrorCode.AuthenticationFailed, "请先登录系统。");
        }

        if (!_currentUser.HasPermission(PermissionCatalog.StoreEdit))
        {
            throw new BusinessException(BizErrorCode.Forbidden, "仅具备门店配置维护权限的本机管理员可操作NexPos云同步设置。");
        }
    }

    private static MemberCloudSyncConfigView ToConfigView(CloudMemberSyncConfig config) => new(
        Endpoint: config.Endpoint,
        StoreId: config.StoreId,
        Enabled: config.Enabled,
        SigningSecretConfigured: !string.IsNullOrWhiteSpace(config.SigningSecretBase64),
        SearchHmacSecretConfigured: !string.IsNullOrWhiteSpace(config.SearchHmacSecretBase64));
}
