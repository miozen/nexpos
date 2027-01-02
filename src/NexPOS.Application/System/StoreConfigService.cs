using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Domain.Shared;
using NexPOS.Domain.System;

namespace NexPOS.Application.System;

/// <summary>
/// 单店门店基础信息、打印配置、品牌定价策略与经营策略管理。
/// </summary>
public sealed class StoreConfigService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<StoreConfigService> _logger;

    public StoreConfigService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<StoreConfigService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<StoreSettingsView> GetStoreSettingsAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreView);
        return ReadAsync(async session =>
        {
            var profile = await session.GetPrimaryStoreProfileAsync(ct);
            if (profile is null)
            {
                throw new BusinessException(BizErrorCode.DatabaseInitFailed, "门店档案尚未初始化。");
            }

            var print = await session.GetPrintConfigAsync(ct) ?? PrintConfig.CreateDefault(DateTime.UtcNow);
            var strategy = await session.GetBusinessStrategyAsync(ct) ?? BusinessStrategy.CreateDefault(DateTime.UtcNow);
            var brands = await session.ListBrandConfigsAsync(ct);

            return new StoreSettingsView(
                new StoreProfileView(
                    profile.Id,
                    profile.StoreCode,
                    profile.StoreName,
                    profile.CashFloatAmount,
                    profile.DefaultLowStockThreshold,
                    profile.LogoPath,
                    profile.IconPath,
                    profile.Remark,
                    profile.ContactPhone,
                    profile.Address),
                new PrintConfigView(
                    print.Header,
                    print.Phone,
                    print.Address,
                    print.WelcomeText,
                    print.FooterText,
                    print.AutoPrint,
                    print.OpenCashDrawer,
                    print.FeedLines),
                new BusinessStrategyView(
                    strategy.LowStockAlertEnabled,
                    strategy.DailyBackupTime,
                    strategy.SnapshotRefreshMinutes,
                    strategy.CloudSyncEnabled,
                    strategy.TrafficOrderThreshold,
                    strategy.TrafficValueThreshold,
                    strategy.TurnoverLeadTime,
                    strategy.TurnoverTargetDays,
                    strategy.DeadStockDays,
                    strategy.WeeklyAnalysisDays,
                    strategy.MonthlyAnalysisDays),
                brands.Select(x => new BrandConfigView(x.Id, x.BrandCode, x.BrandName, x.CouponEnabled)).ToList());
        }, ct);
    }

    public Task UpdateStoreInfoAsync(UpdateStoreInfoRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWriteAsync(async (session, token) =>
        {
            var profile = await session.GetPrimaryStoreProfileAsync(token);
            if (profile is null)
            {
                throw new BusinessException(BizErrorCode.DatabaseInitFailed, "门店档案尚未初始化。");
            }

            profile.UpdateStoreInfo(
                request.StoreName,
                request.LogoPath,
                request.IconPath,
                request.Remark,
                request.ContactPhone,
                request.Address,
                DateTime.UtcNow);
            await session.SaveChangesAsync(token);
            _logger.LogInformation("门店基础信息已更新。StoreId={StoreId}", profile.Id);
        }, ct);
    }

    public Task UpdatePrintConfigAsync(UpdatePrintConfigRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWriteAsync(async (session, token) =>
        {
            var now = DateTime.UtcNow;
            var config = await session.GetPrintConfigAsync(token);
            if (config is null)
            {
                config = PrintConfig.CreateDefault(now);
                await session.AddPrintConfigAsync(config, token);
            }

            config.Update(
                request.Header,
                request.Phone,
                request.Address,
                request.WelcomeText,
                request.FooterText,
                request.AutoPrint,
                request.OpenCashDrawer,
                now,
                request.FeedLines);
            await session.SaveChangesAsync(token);
            _logger.LogInformation("小票打印配置已更新。");
        }, ct);
    }

    public Task UpdateBusinessStrategyAsync(UpdateBusinessStrategyRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWriteAsync(async (session, token) =>
        {
            var now = DateTime.UtcNow;
            var strategy = await session.GetBusinessStrategyAsync(token);
            if (strategy is null)
            {
                strategy = BusinessStrategy.CreateDefault(now);
                await session.AddBusinessStrategyAsync(strategy, token);
            }

            strategy.Update(
                request.LowStockAlertEnabled,
                request.DailyBackupTime,
                request.SnapshotRefreshMinutes,
                request.CloudSyncEnabled,
                now,
                request.TrafficOrderThreshold,
                request.TrafficValueThreshold,
                request.TurnoverLeadTime,
                request.TurnoverTargetDays,
                request.DeadStockDays,
                request.WeeklyAnalysisDays,
                request.MonthlyAnalysisDays);
            await session.SaveChangesAsync(token);
            _logger.LogInformation("经营策略配置已更新。");
        }, ct);
    }

    public Task<long> AddBrandConfigAsync(UpsertBrandConfigRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var brand = BrandConfig.Create(request.BrandCode, request.BrandName, request.CouponEnabled, DateTime.UtcNow);
                if (await session.FindBrandConfigByCodeAsync(brand.BrandCode, token) is not null)
                {
                    throw new BusinessException(BizErrorCode.ValidationFailed, "品牌编码已存在。");
                }

                await session.AddBrandConfigAsync(brand, token);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                return brand.Id;
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    public Task UpdateBrandConfigAsync(long brandId, UpsertBrandConfigRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWriteAsync(async (session, token) =>
        {
            var brand = await session.FindBrandConfigByCodeAsync(request.BrandCode, token);
            if (brand is not null && brand.Id != brandId)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "品牌编码已存在。");
            }

            var tracked = await FindTrackedBrandAsync(session, brandId, token);
            if (tracked is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "品牌配置不存在。");
            }

            tracked.Update(request.BrandCode, request.BrandName, request.CouponEnabled, DateTime.UtcNow);
            await session.SaveChangesAsync(token);
        }, ct);
    }

    public Task RemoveBrandConfigAsync(long brandId, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);

        return ExecuteWriteAsync(async (session, token) =>
        {
            var brand = await FindTrackedBrandAsync(session, brandId, token);
            if (brand is null)
            {
                throw new BusinessException(BizErrorCode.ValidationFailed, "品牌配置不存在。");
            }

            await session.RemoveBrandConfigAsync(brand, token);
            await session.SaveChangesAsync(token);
        }, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }

    private async Task ExecuteWriteAsync(Func<IPersistenceSession, CancellationToken, Task> action, CancellationToken ct)
        => await _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                await action(session, token);
                await session.CommitAsync(token);
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);

    private static async Task<BrandConfig?> FindTrackedBrandAsync(
        IPersistenceSession session,
        long brandId,
        CancellationToken ct)
    {
        var brands = await session.ListBrandConfigsAsync(ct);
        var target = brands.FirstOrDefault(x => x.Id == brandId);
        if (target is null)
        {
            return null;
        }

        // ListBrandConfigsAsync 返回只读快照；通过按编码再次查询获得可跟踪实体。
        return await session.FindBrandConfigByCodeAsync(target.BrandCode, ct);
    }
}
