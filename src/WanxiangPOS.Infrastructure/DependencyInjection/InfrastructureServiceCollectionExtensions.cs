using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WanxiangPOS.Application.Abstractions;
using WanxiangPOS.Application.Goods;
using WanxiangPOS.Application.Inventory;
using WanxiangPOS.Application.Members;
using WanxiangPOS.Application.Pos;
using WanxiangPOS.Application.System;
using WanxiangPOS.Infrastructure.Backup;
using WanxiangPOS.Infrastructure.Logging;
using WanxiangPOS.Infrastructure.Persistence;

namespace WanxiangPOS.Infrastructure.DependencyInjection;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddWanxiangInfrastructure(
        this IServiceCollection services,
        WanxiangStorageOptions storage,
        LogLevel minimumLogLevel = LogLevel.Information)
    {
        ArgumentNullException.ThrowIfNull(storage);

        storage.EnsureDirectoriesExist();

        services.AddSingleton(storage);
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(minimumLogLevel);
            builder.AddProvider(new FileLoggerProvider(storage.LogsDirectory, minimumLogLevel));
        });

        services.AddSingleton<SqlitePragmaInterceptor>();
        services.AddSingleton<IWriteCoordinator, SqliteWriteCoordinator>();

        services.AddDbContextFactory<WanxiangDbContext>((sp, options) =>
        {
            var interceptor = sp.GetRequiredService<SqlitePragmaInterceptor>();
            options.UseSqlite(
                $"Data Source={storage.DatabasePath};Pooling=True;",
                sqlite => sqlite.MigrationsAssembly(typeof(WanxiangDbContext).Assembly.FullName));
            options.AddInterceptors(interceptor);
        });

        services.AddSingleton<IPersistenceSessionFactory, EfPersistenceSessionFactory>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<CurrentUserSession>();
        services.AddSingleton<SystemBootstrapService>();
        services.AddSingleton<AuthenticationService>();
        services.AddSingleton<UserManagementService>();
        services.AddSingleton<RoleManagementService>();
        services.AddSingleton<StoreConfigService>();
        services.AddSingleton<CustomerDisplayConfigService>();
        services.AddSingleton<BackupOperationService>();
        services.AddSingleton<GoodsManagementService>();
        services.AddSingleton<InventoryManagementService>();
        services.AddSingleton<MemberManagementService>();
        services.AddSingleton<PosCashierService>();
        services.AddSingleton<OrderRefundService>();
        services.AddSingleton<OrderQueryService>();
        services.AddSingleton<StartupRuntimeService>();

        return services;
    }
}
