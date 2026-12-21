using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Catalog.Infrastructure.Persistence;
using Npgsql;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), CA-6: los espacios de trabajo que ya tienen <c>wholesale</c> prendido y ninguna lista
/// reciben «Lista base»; nadie más, y ninguna fila se actualiza ni se borra. Las dos tablas de Tenancy que la migración lee por
/// nombre se crean a mano.
/// </summary>
public sealed class BasePriceListBackfillMigrationTests
{
    private const string MigrationSuffix = "_AddBasePriceListsForWholesaleTenants";

    private const string WithoutLists = "01900000-0000-7000-8000-00000000f501";
    private const string WithAList = "01900000-0000-7000-8000-00000000f502";
    private const string Inactive = "01900000-0000-7000-8000-00000000f503";
    private const string CatalogOnly = "01900000-0000-7000-8000-00000000f504";
    private const string BeingDeleted = "01900000-0000-7000-8000-00000000f505";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMigrationAddsTheBaseListOnlyToWholesaleTenantsWithoutLists()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await CreateTenancyTablesAsync(connectionString);
        await using var context = NewCatalogContext(connectionString);
        var (migrator, previous) = Migrator(context);
        await migrator.MigrateAsync(previous, Ct);
        await SeedAsync(connectionString);

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(
            ["Lista base|0.00|AllActive|true|0|0|0|1"], await ListsAsync(connectionString, WithoutLists));
        Assert.Equal(
            ["Mayoristas|5.00|AllActive|true|0|0|0|3"], await ListsAsync(connectionString, WithAList));
        Assert.Equal(
            "2026-09-01 12:00:00+00",
            await ScalarAsync(
                connectionString,
                $"SELECT to_char(updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') || '+00' FROM catalog.price_lists WHERE tenant_id = '{WithAList}'"));
        Assert.Empty(await ListsAsync(connectionString, Inactive));
        Assert.Empty(await ListsAsync(connectionString, CatalogOnly));
        Assert.Empty(await ListsAsync(connectionString, BeingDeleted));
    }

    [Fact]
    public async Task RunningTheMigrationAgainDoesNotAddASecondList()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await CreateTenancyTablesAsync(connectionString);
        await using var context = NewCatalogContext(connectionString);
        var (migrator, previous) = Migrator(context);
        await migrator.MigrateAsync(previous, Ct);
        await SeedAsync(connectionString);
        await migrator.MigrateAsync(null, Ct);

        await migrator.MigrateAsync(previous, Ct);
        await migrator.MigrateAsync(null, Ct);

        Assert.Single(await ListsAsync(connectionString, WithoutLists));
    }

    [Fact]
    public async Task TheMigrationRunsWithoutTenancyTables()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewCatalogContext(connectionString);
        var (migrator, _) = Migrator(context);

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal("0", await ScalarAsync(connectionString, "SELECT count(*)::text FROM catalog.price_lists"));
    }

    private static (IMigrator Migrator, string Previous) Migrator(CatalogDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        var target = migrations.Single(id => id.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        return (context.GetService<IMigrator>(), migrations[migrations.IndexOf(target) - 1]);
    }

    private static CatalogDbContext NewCatalogContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CatalogDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "catalog"))
            .Options);

    private static Task CreateTenancyTablesAsync(string connectionString) =>
        ExecuteAsync(
            connectionString,
            """
            CREATE SCHEMA tenancy;
            CREATE TABLE tenancy.tenant_modules (tenant_id uuid, module_key varchar(32), status varchar(16));
            CREATE TABLE tenancy.tenant_deletions (tenant_id uuid, status varchar(16));
            """);

    private static Task SeedAsync(string connectionString) =>
        ExecuteAsync(
            connectionString,
            $"""
             INSERT INTO tenancy.tenant_modules (tenant_id, module_key, status) VALUES
                 ('{WithoutLists}', 'wholesale', 'active'),
                 ('{WithAList}', 'wholesale', 'active'),
                 ('{Inactive}', 'wholesale', 'inactive'),
                 ('{CatalogOnly}', 'catalog', 'active'),
                 ('{BeingDeleted}', 'wholesale', 'active');
             INSERT INTO tenancy.tenant_deletions (tenant_id, status) VALUES ('{BeingDeleted}', 'requested');
             INSERT INTO catalog.price_lists
                 (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                  excluded_product_ids, show_prices, version, created_at, updated_at)
             VALUES (gen_random_uuid(), '{WithAList}', 'Mayoristas', 5, 'AllActive', ARRAY[]::uuid[], ARRAY[]::uuid[],
                     ARRAY[]::uuid[], true, 3, '2026-09-01T12:00:00Z', '2026-09-01T12:00:00Z');
             """);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<IReadOnlyList<string>> ListsAsync(string connectionString, string tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"""
             SELECT name || '|' || adjustment_percent::text || '|' || visibility || '|' || show_prices::text || '|'
                 || cardinality(category_ids)::text || '|' || cardinality(excluded_category_ids)::text || '|'
                 || cardinality(excluded_product_ids)::text || '|' || version::text
             FROM catalog.price_lists WHERE tenant_id = '{tenantId}' ORDER BY name
             """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var lists = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            lists.Add(reader.GetString(0));
        }

        return lists;
    }
}
