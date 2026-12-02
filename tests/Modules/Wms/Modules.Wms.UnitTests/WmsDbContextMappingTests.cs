using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Warehousing;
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

    [Fact]
    public void TheHandlingLocationIsOnePerWarehouseAndBothNewRolesPassTheCheck()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var warehouse = model.FindEntityType(typeof(Warehouse))!;
        Assert.Equal("handling_location_id", warehouse.FindProperty(nameof(Warehouse.HandlingLocationId))!.GetColumnName());

        var location = model.FindEntityType(typeof(Location))!;
        var handling = location.GetIndexes().Single(index => index.GetDatabaseName() == WmsDbContext.LocationHandlingIndex);
        Assert.True(handling.IsUnique);
        Assert.Equal("role = 'Handling'", handling.GetFilter());
        Assert.Equal(["warehouse_id"], handling.Properties.Select(property => property.GetColumnName()));

        var roles = location.GetCheckConstraints().Single(check => check.Name == "CK_locations_role").Sql;
        Assert.Contains("'Handling'", roles, StringComparison.Ordinal);
        Assert.Contains("'Packing'", roles, StringComparison.Ordinal);
    }
}
