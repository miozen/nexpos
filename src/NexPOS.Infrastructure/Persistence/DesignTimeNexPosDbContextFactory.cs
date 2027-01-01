using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 供 EF Core 标准迁移工具在设计时解析 NexPosDbContext。
/// </summary>
public sealed class DesignTimeNexPosDbContextFactory : IDesignTimeDbContextFactory<NexPosDbContext>
{
    public NexPosDbContext CreateDbContext(string[] args)
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), "nexpos-design-time.db");
        var optionsBuilder = new DbContextOptionsBuilder<NexPosDbContext>();
        optionsBuilder.UseSqlite(
            $"Data Source={tempDbPath}",
            sqlite => sqlite.MigrationsAssembly(typeof(NexPosDbContext).Assembly.FullName));
        optionsBuilder.AddInterceptors(new SqlitePragmaInterceptor());
        return new NexPosDbContext(optionsBuilder.Options);
    }
}
