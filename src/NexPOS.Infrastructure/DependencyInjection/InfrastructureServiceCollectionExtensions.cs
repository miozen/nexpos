using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexPOS.Application.Abstractions;
using NexPOS.Application.CloudSync;
using NexPOS.Application.Finance;
using NexPOS.Application.Goods;
using NexPOS.Application.Inventory;
using NexPOS.Application.Marketing;
using NexPOS.Application.Members;
using NexPOS.Application.Pos;
using NexPOS.Application.System;
using NexPOS.Infrastructure.Backup;
using NexPOS.Infrastructure.CloudSync;
using NexPOS.Infrastructure.Logging;
using NexPOS.Infrastructure.LegacyImport;
using NexPOS.Infrastructure.Persistence;

namespace NexPOS.Infrastructure.DependencyInjection;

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
            var connStr = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = storage.DatabasePath,
                Pooling = true
            }.ToString();
            options.UseSqlite(
                connStr,
                sqlite => sqlite.MigrationsAssembly(typeof(WanxiangDbContext).Assembly.FullName));
            options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
            options.AddInterceptors(interceptor);
        });

        services.AddSingleton<IPersistenceSessionFactory, EfPersistenceSessionFactory>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<WebDavCloudBackupStorageClient>();
        services.AddSingleton<S3CloudBackupStorageClient>();
        services.AddSingleton<ICloudBackupStorageClient, RoutingCloudBackupStorageClient>();
        services.AddSingleton<ILegacyMigrationService, LegacyMoneyPosMigrationService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<CurrentUserSession>();
        services.AddSingleton<SystemBootstrapService>();
        services.AddSingleton<AuthenticationService>();
        services.AddSingleton<UserManagementService>();
        services.AddSingleton<RoleManagementService>();
        services.AddSingleton<StoreConfigService>();
        services.AddSingleton<CustomerDisplayConfigService>();
        services.AddSingleton<BackupOperationService>();
        services.AddSingleton<CloudBackupService>();
        services.AddSingleton<SystemDictService>();
        services.AddSingleton<SystemPermissionService>();
        services.AddSingleton<GoodsManagementService>();
        services.AddSingleton<InventoryManagementService>();
        services.AddSingleton<MemberManagementService>();
        services.AddSingleton<MemberAssetBenefitService>();
        services.AddSingleton<MarketingCouponService>();
        services.AddSingleton<FinanceAnalyticsService>();
        services.AddSingleton<OperatingLedgerService>();
        services.AddSingleton<PosCashierService>();
        services.AddSingleton<OrderRefundService>();
        services.AddSingleton<OrderQueryService>();
        services.AddSingleton<MemberCloudSnapshotAssembler>();
        services.AddSingleton<MemberCloudSyncRequestFactory>();
        services.AddSingleton<ICloudMemberSyncPublisher, HttpsMemberCloudSyncPublisher>();
        services.AddSingleton<MemberCloudSyncService>();
        services.AddSingleton<StartupRuntimeService>();

        return services;
    }
}
