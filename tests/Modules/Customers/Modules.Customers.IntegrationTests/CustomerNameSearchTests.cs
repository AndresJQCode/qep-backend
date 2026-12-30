using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Customers.Infrastructure.Persistence;
using Modules.Geography.Infrastructure.Persistence;
using Npgsql;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>Spec 934 contra la base: la búsqueda por nombre o razón social sin tildes, los índices de expresión que la sirven y
/// la migración que los crea.</summary>
public sealed class CustomerNameSearchTests
{
    private const string NameIndex = "IX_customers_name_folded_trgm";
    private const string BusinessNameIndex = "IX_customers_business_name_folded_trgm";
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    [Fact]
    public async Task TheFoldedIndexesExistOnNameAndBusinessName()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();

        var definitions = await ColumnAsync(
            connection,
            $"""
            SELECT indexdef FROM pg_indexes
            WHERE schemaname = 'customers' AND indexname IN ('{NameIndex}', '{BusinessNameIndex}')
            """);

        Assert.Equal(2, definitions.Count);
        Assert.All(definitions, definition =>
        {
            Assert.Contains("fold_accents", definition);
            Assert.Contains("gin_trgm_ops", definition);
        });
    }

    [Fact]
    public async Task FoldAccentsRemovesAccentsAndIsImmutable()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();

        var folded = await ColumnAsync(connection, "SELECT customers.fold_accents('Muñoz PÉREZ')");
        var volatility = await ColumnAsync(
            connection,
            "SELECT provolatile FROM pg_proc WHERE oid = 'customers.fold_accents(text)'::regprocedure");

        Assert.Equal("Munoz PEREZ", Assert.Single(folded));
        Assert.Equal("i", Assert.Single(volatility));
    }

    [Fact]
    public async Task RevertingDropsTheIndexesAndTheFunctionAndKeepsTheExtension()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await MigrateGeographyToLatestAsync(connectionString);
        await using var context = NewCustomersContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var migrations = context.Database.GetMigrations().ToList();
        var added = migrations.Single(id => id.EndsWith("_AddCustomerNameSearchIndexes", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(added) - 1];
        await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);
        var customerId = Guid.NewGuid();
        await InsertAsync(connectionString, Tenant, customerId, "Ana Pérez", "Lulo SAS");
        await migrator.MigrateAsync(added, TestContext.Current.CancellationToken);

        await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);

        Assert.Empty(await ColumnAsync(
            connectionString,
            $"SELECT indexname FROM pg_indexes WHERE indexname IN ('{NameIndex}', '{BusinessNameIndex}')"));
        Assert.Empty(await ColumnAsync(connectionString, "SELECT proname FROM pg_proc WHERE proname = 'fold_accents'"));
        Assert.Single(await ColumnAsync(connectionString, "SELECT extname FROM pg_extension WHERE extname = 'unaccent'"));
        Assert.Equal(
            "Ana Pérez|Lulo SAS",
            Assert.Single(await ColumnAsync(
                connectionString,
                $"SELECT name || '|' || business_name FROM customers.customers WHERE id = '{customerId}'")));
    }

    // Por SQL: las pruebas tratan de la consulta y de la migración, no de las reglas de alta. Incompleto no exige más columnas.
    private static Task InsertAsync(
        string connection, Guid tenant, Guid id, string name, string? businessName = null, bool active = true,
        Guid? mergedInto = null) =>
        ExecuteAsync(
            connection,
            """
            INSERT INTO customers.customers
                (id, tenant_id, name, business_name, is_active, merged_into_id, with_retention, vat_surplus, version, created_at,
                 updated_at, completeness)
            VALUES (@id, @tenant, @name, @businessName, @active, @mergedInto, false, false, 1, now(), now(), 'Incomplete')
            """,
            new NpgsqlParameter("id", id),
            new NpgsqlParameter("tenant", tenant),
            new NpgsqlParameter("name", name),
            new NpgsqlParameter("businessName", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)businessName ?? DBNull.Value },
            new NpgsqlParameter("active", active),
            new NpgsqlParameter("mergedInto", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)mergedInto ?? DBNull.Value });

    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<string>> ColumnAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetValue(0).ToString()!);
        }

        return values;
    }

    private static async Task MigrateGeographyToLatestAsync(string connectionString)
    {
        await using var geography = new GeographyDbContext(
            new DbContextOptionsBuilder<GeographyDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "geography"))
                .Options);
        await geography.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    private static CustomersDbContext NewCustomersContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CustomersDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "customers"))
            .Options);
}
