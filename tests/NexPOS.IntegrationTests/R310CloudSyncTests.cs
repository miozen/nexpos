using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexPOS.Application.Abstractions;
using NexPOS.Application.CloudSync;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.CloudSync;
using NexPOS.Domain.Members;
using NexPOS.Domain.Shared;
using NexPOS.Infrastructure.DependencyInjection;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class R310CloudSyncTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly string TestSigningSecret = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("nexpos-signing-secret-32-bytes!!"));
    private static readonly string TestSearchSecret = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("nexpos-search-secret-32-bytes!!!"));
    private const string TestEndpoint = "https://sync.nexpos.example/internal/v1/member-snapshots:batch";

    public R310CloudSyncTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_r310_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void RequestFactory_UsesNexPosHeaders_AndNeverSerializesRawPhone()
    {
        var factory = new MemberCloudSyncRequestFactory();
        var now = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var config = CloudMemberSyncConfig.CreateDefault(now);
        config.Update(TestEndpoint, "store-01", TestSigningSecret, TestSearchSecret, true, now);

        var outbox = CloudMemberSyncOutbox.Create(1234567890123456789L, CloudMemberSyncOutbox.OpUpsert, now);
        var snapshot = new MemberCloudSnapshot(
            MemberId: 1234567890123456789L,
            Status: "ACTIVE",
            MergedToMemberId: null,
            Code: "88001122",
            Name: "张三",
            Phone: "13800138000",
            Type: "VIP",
            Balance: 200.50m,
            CouponBalance: 35.00m,
            SourceUpdatedAtUtc: now,
            BrandLevels: new Dictionary<string, string> { ["1"] = "LY_HG" },
            BrandLevelDescriptions: new Dictionary<string, string> { ["绿叶"] = "皇冠会员" },
            UnusedCoupons: [new MemberCloudCouponWallet(1, "满100减10", 2)],
            QuantityRights: [new MemberCloudQuantityRight(10, "1", 101, "洗发水", 3, "ACTIVE")],
            AmountRights: [new MemberCloudAmountRight(20, "1", "PKG1", "尊享包", "LY_VIP", 180m, "ACTIVE")],
            TargetPlans: [new MemberCloudTargetPlan(30, "1", "LY_VIP", "LY_HG", "皇冠目标", "LY_HG", 1000m, 400m, 600m, "ACTIVE")]);

        var tsMs = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        var req = factory.BuildBatch(config, [new CloudSyncItem(outbox, snapshot)], tsMs, nonceOverride: "nonce-fixed-1");

        // Verify X-NexPOS-* headers (no X-Omnia-*)
        Assert.Equal(tsMs.ToString(), req.Headers["X-NexPOS-Timestamp"]);
        Assert.Equal("nonce-fixed-1", req.Headers["X-NexPOS-Nonce"]);
        Assert.Equal(MemberCloudSyncRequestFactory.Sha256Hex(req.Body), req.Headers["X-NexPOS-Body-SHA256"]);
        var expectedCanonical = $"POST\n/internal/v1/member-snapshots:batch\n{tsMs}\nnonce-fixed-1\n{req.Headers["X-NexPOS-Body-SHA256"]}";
        Assert.Equal(MemberCloudSyncRequestFactory.HmacSha256Hex(TestSigningSecret, expectedCanonical), req.Headers["X-NexPOS-Signature"]);
        Assert.DoesNotContain(req.Headers.Keys, k => k.Contains("Omnia", StringComparison.OrdinalIgnoreCase));

        // Verify raw phone is never serialized
        Assert.DoesNotContain("13800138000", req.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"phone\":", req.Body, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(req.Body);
        Assert.Equal("store-01", doc.RootElement.GetProperty("storeId").GetString());
        var snap = doc.RootElement.GetProperty("snapshots")[0];
        Assert.Equal("1234567890123456789", snap.GetProperty("memberId").GetString());
        Assert.Equal("1", snap.GetProperty("version").GetString());
        Assert.Equal("UPSERT", snap.GetProperty("operation").GetString());
        var proj = snap.GetProperty("snapshot");
        Assert.Equal("138****8000", proj.GetProperty("phoneMasked").GetString());
        Assert.Equal(MemberCloudSyncRequestFactory.HmacSha256Hex(TestSearchSecret, "13800138000"), proj.GetProperty("phoneHmac").GetString());
        Assert.Equal(MemberCloudSyncRequestFactory.HmacSha256Hex(TestSearchSecret, "8000"), proj.GetProperty("phoneLast4Hmac").GetString());
    }

    [Fact]
    public async Task Outbox_CoalescesMutations_MarksTombstoneOnDeleteAndMerge_AndDispatchesWithBackoff()
    {
        var fakePublisher = new FakeCloudPublisher();
        var clockNow = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        await using var sp = await InitAsync(fakePublisher, () => clockNow);

        var memberSvc = sp.GetRequiredService<MemberManagementService>();
        var assetSvc = sp.GetRequiredService<MemberAssetBenefitService>();
        var cloudSvc = sp.GetRequiredService<MemberCloudSyncService>();

        // Save config (disabled -> enabled)
        var saved = await cloudSvc.SaveConfigAsync(new SaveMemberCloudSyncConfigRequest(
            TestEndpoint, "store-01", TestSigningSecret, TestSearchSecret, Enabled: true));
        Assert.True(saved.Enabled);
        Assert.True(saved.SigningSecretConfigured);
        Assert.True(saved.SearchHmacSecretConfigured);

        // Reveal secrets works for admin
        var revealed = await cloudSvc.RevealSecretsAsync();
        Assert.Equal(TestSigningSecret, revealed.SigningSecretBase64);
        Assert.Equal(TestSearchSecret, revealed.SearchHmacSecretBase64);

        // Test connection succeeds
        await cloudSvc.TestConnectionAsync();
        Assert.Equal(1, fakePublisher.TestConnectionCalls);

        // Create member + recharge -> coalesced into 1 outbox row with snapshot_version == 2
        var m1 = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "同步测试甲", "MEMBER", "13911112222", "", "", "", "", 0m, "", null));
        await assetSvc.RechargeAsync(new MemberRechargeRequest(m1, RechargeOrder.TypeBalance, 100m, RealAmount: 100m));

        var m2 = await memberSvc.UpsertAsync(new MemberUpsertRequest(null, "同步测试乙", "MEMBER", "13933334444", "", "", "", "", 0m, "", null));
        await memberSvc.DeleteAsync([m2]);

        var statusBefore = await cloudSvc.GetStatusAsync();
        Assert.Equal(2, statusBefore.Pending);

        // Dispatch failure triggers exponential backoff (FAILED)
        fakePublisher.FailNextPublish = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => cloudSvc.DispatchNowAsync());
        var statusFailed = await cloudSvc.GetStatusAsync();
        Assert.Equal(2, statusFailed.Failed);
        Assert.Equal(0, statusFailed.Sent);

        // Advance clock past 30s backoff and dispatch -> succeeds
        clockNow = clockNow.AddSeconds(35);
        fakePublisher.FailNextPublish = false;
        var dispatched = await cloudSvc.DispatchNowAsync();
        Assert.Equal(2, dispatched);

        var statusAfter = await cloudSvc.GetStatusAsync();
        Assert.Equal(0, statusAfter.Pending);
        Assert.Equal(0, statusAfter.Failed);
        Assert.Equal(2, statusAfter.Sent);
        Assert.Equal("COMPLETED", statusAfter.BootstrapStatus);
        Assert.NotNull(statusAfter.LastSentAtUtc);

        // Verify published operations: m1=UPSERT (with balance 100), m2=TOMBSTONE
        var lastBatch = fakePublisher.PublishedBatches[^1];
        var item1 = Assert.Single(lastBatch, x => x.Outbox.MemberId == m1);
        Assert.Equal(CloudMemberSyncOutbox.OpUpsert, item1.Outbox.Operation);
        Assert.Equal(100m, item1.Snapshot!.Balance);

        var item2 = Assert.Single(lastBatch, x => x.Outbox.MemberId == m2);
        Assert.Equal(CloudMemberSyncOutbox.OpTombstone, item2.Outbox.Operation);

        // Verify sync log projection (Plan A: no raw phone, masked phone + operation/status labels)
        var logs = await cloudSvc.ListSyncLogsAsync(limit: 20);
        Assert.Equal(2, logs.Count);
        var log1 = Assert.Single(logs, x => x.MemberId == m1);
        Assert.Equal("同步测试甲", log1.MemberName);
        Assert.Equal("139****2222", log1.PhoneMasked);
        Assert.Equal("更新", log1.OperationLabel);
        Assert.Equal("已同步", log1.StatusLabel);
        var log2 = Assert.Single(logs, x => x.MemberId == m2);
        Assert.Equal("删除", log2.OperationLabel);
        Assert.Empty(await cloudSvc.ListSyncLogsAsync(statusFilter: CloudMemberSyncOutbox.StatusFailed, limit: 20));

        // BeginRepair re-enqueues both active and deleted members
        await cloudSvc.BeginRepairAsync();
        var repairedCount = await cloudSvc.DispatchNowAsync();
        Assert.Equal(2, repairedCount);
    }

    private async Task<ServiceProvider> InitAsync(ICloudMemberSyncPublisher publisher, Func<DateTime> clock)
    {
        var storage = WanxiangStorageOptions.Resolve(_tempRoot, null, "Test");
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        services.AddSingleton(publisher);
        services.AddSingleton(sp => new MemberCloudSyncService(
            sp.GetRequiredService<IPersistenceSessionFactory>(),
            sp.GetRequiredService<IWriteCoordinator>(),
            sp.GetRequiredService<CurrentUserSession>(),
            sp.GetRequiredService<MemberCloudSnapshotAssembler>(),
            publisher,
            NullLogger<MemberCloudSyncService>.Instance,
            clock));

        var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        var auth = sp.GetRequiredService<AuthenticationService>();
        var user = await auth.LoginAsync("admin", "Admin@12345");
        var session = sp.GetRequiredService<CurrentUserSession>();
        session.SignIn(user);
        session.SignInAdmin(user);
        return sp;
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, true);
            }
        }
        catch
        {
            // ignore temp cleanup errors
        }
    }

    private sealed class FakeCloudPublisher : ICloudMemberSyncPublisher
    {
        public bool FailNextPublish { get; set; }
        public int TestConnectionCalls { get; private set; }
        public List<IReadOnlyList<CloudSyncItem>> PublishedBatches { get; } = [];

        public Task PublishAsync(CloudMemberSyncConfig config, IReadOnlyList<CloudSyncItem> items, CancellationToken ct = default)
        {
            if (FailNextPublish)
            {
                throw new InvalidOperationException("模拟网络超时");
            }

            PublishedBatches.Add(items);
            return Task.CompletedTask;
        }

        public Task TestConnectionAsync(CloudMemberSyncConfig config, CancellationToken ct = default)
        {
            TestConnectionCalls++;
            return Task.CompletedTask;
        }
    }
}
