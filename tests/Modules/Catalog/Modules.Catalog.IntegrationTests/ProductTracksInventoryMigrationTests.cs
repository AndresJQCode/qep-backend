using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Catalog.Infrastructure.Persistence;
using Npgsql;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 («maneja inventario»): todo producto de antes queda manejando inventario, salvo los
/// servicios; y la columna tiene default de base, para el pod viejo que no la conoce.
/// </summary>
public sealed class ProductTracksInventoryMigrationTests
{
    private const string MigrationSuffix = "_AddProductTracksInventory";

    private const string TenantId = "01900000-0000-7000-8000-00000000e301";
    private const string PhysicalId = "01900000-0000-7000-8000-00000000e302";
    private const string ServiceId = "01900000-0000-7000-8000-00000000e303";

    [Fact]
    public async Task ExistingProductsTrackInventoryAndServicesDoNot()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewCatalogContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(target) - 1];

        await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);
        await InsertAsync(connectionString, PhysicalId, "Physical");
        await InsertAsync(connectionString, ServiceId, "Service");

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.True(await TracksInventoryAsync(connectionString, PhysicalId));
        Assert.False(await TracksInventoryAsync(connectionString, ServiceId));
    }

    [Fact]
    public async Task ARowInsertedWithoutTheColumnTracksInventory()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewCatalogContext(connectionString);
        await context.GetService<IMigrator>().MigrateAsync(null, TestContext.Current.CancellationToken);

        await InsertAsync(connectionString, PhysicalId, "Physical");

        Assert.True(await TracksInventoryAsync(connectionString, PhysicalId));
    }

    private static CatalogDbContext NewCatalogContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CatalogDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "catalog"))
            .Options);

    private static async Task InsertAsync(string connectionString, string id, string kind)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"""
             INSERT INTO catalog.products (id, tenant_id, name, kind, is_active, version, created_at, updated_at)
             VALUES ('{id}', '{TenantId}', 'Vela', '{kind}', true, 1,
                     '2026-09-01T12:00:00Z', '2026-09-01T12:00:00Z');
             """,
            connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<bool> TracksInventoryAsync(string connectionString, string id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT tracks_inventory FROM catalog.products WHERE id = '{id}'", connection);
        return (bool)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
