using Microsoft.Extensions.Logging;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Domain.System;

namespace WanxiangPOS.Application.System;

/// <summary>
/// 客显副屏配置用例（D-027 #6）：对应旧版 GET/PUT /common/display-settings，
/// 四项 welcomeText/promoThreshold/promoTemplate/paymentCodes 落 customer_display_config 表。
/// </summary>
public sealed class CustomerDisplayConfigService
{
    private readonly IPersistenceSessionFactory _sessionFactory;
    private readonly IWriteCoordinator _writeCoordinator;
    private readonly CurrentUserSession _currentUser;
    private readonly ILogger<CustomerDisplayConfigService> _logger;

    public CustomerDisplayConfigService(
        IPersistenceSessionFactory sessionFactory,
        IWriteCoordinator writeCoordinator,
        CurrentUserSession currentUser,
        ILogger<CustomerDisplayConfigService> logger)
    {
        _sessionFactory = sessionFactory;
        _writeCoordinator = writeCoordinator;
        _currentUser = currentUser;
        _logger = logger;
    }

    public Task<CustomerDisplayConfigView> GetAsync(CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreView);
        return ReadAsync(async session =>
        {
            var config = await session.GetCustomerDisplayConfigAsync(ct)
                         ?? CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
            return new CustomerDisplayConfigView(
                config.WelcomeText, config.PromoThreshold, config.PromoTemplate, config.PaymentCodes);
        }, ct);
    }

    /// <summary>读取配置供客显状态初始化（不强制权限，由已鉴权的界面入口调用）。</summary>
    public Task<CustomerDisplayConfigView> GetForDisplayAsync(CancellationToken ct = default)
        => ReadAsync(async session =>
        {
            var config = await session.GetCustomerDisplayConfigAsync(ct)
                         ?? CustomerDisplayConfig.CreateDefault(DateTime.UtcNow);
            return new CustomerDisplayConfigView(
                config.WelcomeText, config.PromoThreshold, config.PromoTemplate, config.PaymentCodes);
        }, ct);

    public Task UpdateAsync(UpdateCustomerDisplayConfigRequest request, CancellationToken ct = default)
    {
        _currentUser.EnsurePermission(PermissionCatalog.StoreEdit);
        ArgumentNullException.ThrowIfNull(request);

        return _writeCoordinator.ExecuteWriteAsync(async token =>
        {
            await using var session = await _sessionFactory.CreateSessionAsync(token);
            await session.BeginTransactionAsync(token);
            try
            {
                var now = DateTime.UtcNow;
                var config = await session.GetCustomerDisplayConfigAsync(token);
                if (config is null)
                {
                    config = CustomerDisplayConfig.CreateDefault(now);
                    await session.AddCustomerDisplayConfigAsync(config, token);
                }

                config.Update(
                    request.WelcomeText,
                    request.PromoThreshold,
                    request.PromoTemplate,
                    request.PaymentCodes,
                    now);
                await session.SaveChangesAsync(token);
                await session.CommitAsync(token);
                _logger.LogInformation("客显配置已更新。");
            }
            catch
            {
                await session.RollbackAsync(token);
                throw;
            }
        }, ct);
    }

    private async Task<T> ReadAsync<T>(Func<IPersistenceSession, Task<T>> action, CancellationToken ct)
    {
        await using var session = await _sessionFactory.CreateSessionAsync(ct);
        return await action(session);
    }
}
