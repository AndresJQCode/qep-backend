using Microsoft.EntityFrameworkCore;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests;

/// <summary>El modelo de EF de Wms contra su snapshot, sin abrir una base: ningún cambio de modelo queda sin migración (mismo
/// criterio que <c>StorageDbContextMappingTests</c>).</summary>
public sealed class WmsDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
