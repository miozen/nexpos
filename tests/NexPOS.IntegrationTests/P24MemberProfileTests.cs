using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexPOS.Application.Abstractions;
using NexPOS.Application.Goods;
using NexPOS.Application.Members;
using NexPOS.Application.System;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;
using NexPOS.Infrastructure.DependencyInjection;
using NexPOS.Infrastructure.Persistence;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class P24MemberProfileTests : IDisposable
{
    private readonly string _tempRoot;

    public P24MemberProfileTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"wx_p24_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Upsert_List_AndDeleteGuard_FollowLegacyBehavior()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var service = sp.GetRequiredService<MemberManagementService>();
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("会员测试品牌", null, null));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("SILVER", "银卡", 1, true));

        var plainId = await AddMemberAsync(service, "普通会员", "13800138000");
        var guardedId = await AddMemberAsync(service, "带品牌会员", "13900139000",
            new Dictionary<string, string> { [brandId.ToString()] = "SILVER" });

        var detail = await service.GetDetailAsync(plainId);
        Assert.NotNull(detail);
        Assert.Equal(8, detail!.Code.Length);
        Assert.All(detail.Code, c => Assert.True(char.IsDigit(c)));
        Assert.Contains((await service.ListMembersAsync(new MemberQuery(null, null, null, null))).Items,
            x => x.Id == detail.Id);

        var guardedDetail = await service.GetDetailAsync(guardedId);
        Assert.NotNull(guardedDetail);
        Assert.Equal("会员测试品牌", Assert.Single(guardedDetail!.BrandLevelDesc).Key);
        Assert.Equal("银卡", Assert.Single(guardedDetail.BrandLevelDesc).Value);

        var denied = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteAsync([guardedId]));
        Assert.Equal(BizErrorCode.MemberDeleteGuard, denied.ErrorCode);
        Assert.Contains("存在品牌等级记录", denied.Message);

        await service.DeleteAsync([plainId]);
        var afterDelete = await service.GetDetailAsync(plainId);
        Assert.True(afterDelete!.Deleted);
        Assert.DoesNotContain((await service.ListMembersAsync(new MemberQuery(null, null, null, null))).Items,
            x => x.Id == afterDelete.Id);
    }

    [Fact]
    public async Task Import_AccumulatesAssets_AndExportIncludesDeletedMembers()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var service = sp.GetRequiredService<MemberManagementService>();
        var goods = sp.GetRequiredService<GoodsManagementService>();
        var brandId = await goods.AddBrandAsync(new CreateProductBrandRequest("导入品牌", null, null));
        await goods.UpsertMemberLevelAsync(new UpsertMemberLevelRequest("GOLD", "金卡", 1, true));

        var template = await service.BuildTemplateAsync();
        Assert.Equal("会员数据填写区", template.SheetName);
        Assert.Equal("智能会员导入模板.xlsx", template.FileName);
        Assert.Equal("*会员姓名(必填)", template.Headers[0]);
        Assert.Equal("[品牌特权] 导入品牌", template.Headers[5]);

        var brandLevels = new Dictionary<string, string> { [brandId.ToString()] = "金卡" };
        var first = await service.ImportMembersAsync([
            new MemberImportRow("老会员", "13800138000", 100m, 10m, 2, brandLevels)
        ]);
        Assert.Contains("成功新增 1 位", first);

        var memberId = (await service.GetDetailAsync((await service.ListMembersAsync(new MemberQuery(null, null, null, null))).Items[0].Id))!.Id;
        var afterFirst = await service.GetDetailAsync(memberId);
        Assert.Equal(100m, afterFirst!.Balance);
        Assert.Equal(10m, afterFirst.Coupon);
        Assert.Equal(2, afterFirst.VoucherCount);

        var second = await service.ImportMembersAsync([
            new MemberImportRow("老会员", "13800138000", 50m, 5m, 1, brandLevels)
        ]);
        Assert.Contains("更新 1 位老会员资产", second);

        var afterSecond = await service.GetDetailAsync(memberId);
        Assert.Equal(150m, afterSecond!.Balance);
        Assert.Equal(15m, afterSecond.Coupon);
        Assert.Equal(3, afterSecond.VoucherCount);
        Assert.Equal("金卡", Assert.Single(afterSecond.BrandLevelDesc).Value);

        var logs = await service.QueryLogsAsync(new MemberLogQuery(memberId, null, null, null, Size: 50));
        Assert.Equal(6, logs.Total);
        Assert.All(logs.Items, x => Assert.Equal("IMPORT", x.OperateType));

        var deletedId = await AddMemberAsync(service, "待删除会员", "13700137000");
        await service.DeleteAsync([deletedId]);
        var export = await service.ExportAssetsAsync();
        Assert.Equal("老会员数据", export.SheetName);
        Assert.Equal("门店全量会员资产大表.xlsx", export.FileName);
        Assert.Contains(export.Rows, row => row[0].ToString() == "待删除会员");
    }

    [Fact]
    public async Task Merge_TransfersBalanceAndCoupons_AndReplayIsIdempotent()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var service = sp.GetRequiredService<MemberManagementService>();
        var sourceId = await AddMemberAsync(service, "来源会员", "13811110000");
        var targetId = await AddMemberAsync(service, "目标会员", "13911110000");

        await service.ImportMembersAsync([
            new MemberImportRow("来源会员", "13811110000", 80m, 0m, 2, new Dictionary<string, string>())
        ]);
        await service.ImportMembersAsync([
            new MemberImportRow("目标会员", "13911110000", 20m, 0m, 0, new Dictionary<string, string>())
        ]);

        var preview = await service.MergePreviewAsync(sourceId, targetId);
        Assert.True(preview.MergeAllowed);
        Assert.Equal(2, preview.SourceUnusedCouponCount);
        Assert.Equal(80m, preview.Source.Balance);

        var command = new MemberMergeCommand("MERGE-TEST-001", sourceId, targetId, "重复档案合并");
        await service.MergeAsync(command);

        var source = await service.GetDetailAsync(sourceId);
        var target = await service.GetDetailAsync(targetId);
        Assert.True(source!.Deleted);
        Assert.Equal(0m, source.Balance);
        Assert.Equal(0, source.VoucherCount);
        Assert.Equal(100m, target!.Balance);
        Assert.Equal(2, target.VoucherCount);

        var sourceLogs = await service.QueryLogsAsync(new MemberLogQuery(sourceId, null, null, "MERGE", Size: 50));
        var targetLogs = await service.QueryLogsAsync(new MemberLogQuery(targetId, null, null, "MERGE", Size: 50));
        Assert.Single(sourceLogs.Items);
        Assert.Single(targetLogs.Items);

        await service.MergeAsync(command);
        var replaySource = await service.GetDetailAsync(sourceId);
        Assert.True(replaySource!.Deleted);
    }

    [Fact]
    public async Task QuickSearch_ReturnsEveryPhoneMatch_AndDoesNotMatchCardNumber()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var service = sp.GetRequiredService<MemberManagementService>();
        var first = await AddMemberAsync(service, "尾号相同甲", "13800138000");
        var second = await AddMemberAsync(service, "尾号相同乙", "13900138000");
        var other = await AddMemberAsync(service, "无关会员", "13700137000");

        var matches = await service.SearchMembersAsync("8000");
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, x => x.Id == first);
        Assert.Contains(matches, x => x.Id == second);
        Assert.DoesNotContain(matches, x => x.Id == other);

        // 旧版 pos-search 只按姓名/手机号模糊查，不提供“按完整卡号搜索”。
        var detail = await service.GetDetailAsync(first);
        Assert.NotNull(detail);
        var byCode = await service.SearchMembersAsync(detail!.Code);
        Assert.DoesNotContain(byCode, x => x.Id == first && !x.Phone.Contains(detail.Code, StringComparison.Ordinal));
    }

    [Fact]
    public async Task QuickSearch_ReturnsAllCandidatesWithoutTruncation()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var service = sp.GetRequiredService<MemberManagementService>();
        for (var i = 0; i < 55; i++)
        {
            await AddMemberAsync(service, $"候选会员{i:D2}", $"138{i:D4}9000");
        }

        var matches = await service.SearchMembersAsync("9000");
        Assert.Equal(55, matches.Count);
    }

    [Fact]
    public async Task MemberOperations_AreCheckedInApplicationLayer()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var roles = sp.GetRequiredService<RoleManagementService>();
        var users = sp.GetRequiredService<UserManagementService>();
        var auth = sp.GetRequiredService<AuthenticationService>();
        var roleId = await roles.CreateRoleAsync("MEMBER_VIEWER", "会员查看员", null);
        await roles.SetRolePermissionsAsync(roleId, [PermissionCatalog.MemberView]);
        await users.CreateUserAsync(new CreateUserRequest("memberviewer", "会员查看员", "Viewer@12345", [roleId]));
        auth.Logout();
        await auth.LoginAsync("memberviewer", "Viewer@12345");

        var service = sp.GetRequiredService<MemberManagementService>();
        Assert.NotNull(await service.ListMembersAsync(new MemberQuery(null, null, null, null)));

        var addDenied = await Assert.ThrowsAsync<BusinessException>(() => AddMemberAsync(service, "越权新增", "13800000000"));
        Assert.Equal(BizErrorCode.Forbidden, addDenied.ErrorCode);

        var importDenied = await Assert.ThrowsAsync<BusinessException>(() => service.ImportMembersAsync([
            new MemberImportRow("越权导入", "13800000001", 0m, 0m, 0, new Dictionary<string, string>())
        ]));
        Assert.Equal(BizErrorCode.Forbidden, importDenied.ErrorCode);

        var deleteDenied = await Assert.ThrowsAsync<BusinessException>(() => service.DeleteAsync([1L]));
        Assert.Equal(BizErrorCode.Forbidden, deleteDenied.ErrorCode);

        var mergeDenied = await Assert.ThrowsAsync<BusinessException>(() =>
            service.MergeAsync(new MemberMergeCommand("MERGE-FORBIDDEN", 1L, 2L, "越权合并")));
        Assert.Equal(BizErrorCode.Forbidden, mergeDenied.ErrorCode);
    }

    [Fact]
    public async Task P24Migration_CreatesMemberTablesAndPreservesExistingIdentityData()
    {
        var storage = CreateStorage();
        await using var sp = BuildProvider(storage);
        var summary = await sp.GetRequiredService<StartupRuntimeService>().InitializeRuntimeAsync();
        await LoginAdminAsync(sp);

        var factory = sp.GetRequiredService<IDbContextFactory<WanxiangDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId=$id";
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = "$id";
            parameter.Value = "20261201111500_P24MemberProfile";
            cmd.Parameters.Add(parameter);
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        foreach (var table in new[] { "member_profile", "member_brand_level", "member_log", "member_merge" })
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name";
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = "$name";
            parameter.Value = table;
            cmd.Parameters.Add(parameter);
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        Assert.Equal("store-01", summary.StoreProfile.StoreCode);
        Assert.NotNull(sp.GetRequiredService<CurrentUserSession>().Current);
    }

    private static async Task<long> AddMemberAsync(
        MemberManagementService service,
        string name,
        string phone,
        Dictionary<string, string>? brandLevels = null)
        => await service.UpsertAsync(new MemberUpsertRequest(
            null, name, "MEMBER", phone, null, null, null, null, 0m, null, brandLevels));

    private static async Task LoginAdminAsync(ServiceProvider sp)
        => await sp.GetRequiredService<AuthenticationService>().LoginAsync("admin", SystemBootstrapService.InitialAdminPassword);

    private WanxiangStorageOptions CreateStorage()
        => WanxiangStorageOptions.Resolve(
            explicitDataDir: Path.Combine(_tempRoot, Guid.NewGuid().ToString("N")),
            environmentName: "Testing");

    private static ServiceProvider BuildProvider(WanxiangStorageOptions storage)
    {
        var services = new ServiceCollection();
        services.AddWanxiangInfrastructure(storage);
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
