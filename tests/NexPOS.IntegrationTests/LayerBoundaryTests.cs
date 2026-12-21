using System.Reflection;
using Microsoft.EntityFrameworkCore;
using NexPOS.Application.System;
using Xunit;

namespace NexPOS.IntegrationTests;

public sealed class LayerBoundaryTests
{
    [Fact]
    public void ApplicationAssembly_MustNotDependOnInfrastructureOrEfCore()
    {
        var appAssembly = typeof(StartupRuntimeService).Assembly;
        var referenced = appAssembly.GetReferencedAssemblies().Select(a => a.Name).ToList();

        Assert.DoesNotContain(referenced, name =>
            string.Equals(name, "NexPOS.Infrastructure", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referenced, name =>
            name is not null && name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referenced, name =>
            name is not null && name.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WanxiangDbContext_ModelMatchesInitialCreateMigrationWithoutPendingChanges()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wx_model_check_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "model.db");
            var options = new DbContextOptionsBuilder<NexPOS.Infrastructure.Persistence.WanxiangDbContext>()
                .UseSqlite(
                    $"Data Source={dbPath};Pooling=False;",
                    sqlite => sqlite.MigrationsAssembly(typeof(NexPOS.Infrastructure.Persistence.WanxiangDbContext).Assembly.FullName))
                .Options;

            await using var db = new NexPOS.Infrastructure.Persistence.WanxiangDbContext(options);
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
