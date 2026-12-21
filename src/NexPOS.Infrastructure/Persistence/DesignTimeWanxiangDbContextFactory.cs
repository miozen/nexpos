using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 供 EF Core 标准迁移工具在设计时解析 WanxiangDbContext。
/// </summary>
public sealed class DesignTimeWanxiangDbContextFactory : IDesignTimeDbContextFactory<WanxiangDbContext>
{
    public WanxiangDbContext CreateDbContext(string[] args)
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), "wanxiang-design-time.db");
        var optionsBuilder = new DbContextOptionsBuilder<WanxiangDbContext>();
        optionsBuilder.UseSqlite(
            $"Data Source={tempDbPath}",
            sqlite => sqlite.MigrationsAssembly(typeof(WanxiangDbContext).Assembly.FullName));
        optionsBuilder.AddInterceptors(new SqlitePragmaInterceptor());
        return new WanxiangDbContext(optionsBuilder.Options);
    }
}
