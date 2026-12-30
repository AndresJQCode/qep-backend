using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Customers.Application;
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
    private static readonly Guid OtherTenant = Guid.Parse(OtherTenantId);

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

    [Theory]
    [InlineData("perez", "Ana Pérez")]
    [InlineData("Pérez", "Ana Perez")]
    [InlineData("munoz", "Luis Muñoz")]
    [InlineData("MUÑOZ", "Luis Munoz")]
    [InlineData(" perez ", "Ana Pérez")]
    public async Task ANameMatchesWithoutAccentsOrCase(string term, string name)
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        var expected = Guid.NewGuid();
        await InsertAsync(connection, Tenant, expected, name);
        await InsertAsync(connection, Tenant, Guid.NewGuid(), "Otra Persona");

        var found = await SearchAsync(lease.Factory, Tenant, term);

        Assert.Equal([expected], found);
    }

    [Fact]
    public async Task ABusinessNameMatches()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        var carla = Guid.NewGuid();
        await InsertAsync(connection, Tenant, carla, "Carla Ruiz", "Lulo SAS");
        await InsertAsync(connection, Tenant, Guid.NewGuid(), "Sin Razón Social");

        var found = await SearchAsync(lease.Factory, Tenant, "lulo");

        Assert.Equal([carla], found);
    }

    // Los últimos dos son los de ancho completo: unaccent los convierte en comodines, así que el escape va después.
    [Theory]
    [InlineData("100%", "Aseo 100% Puro")]
    [InlineData("d_N", "Red_Norte")]
    [InlineData("r\\E", "Sur\\Este")]
    [InlineData("％", "Aseo 100% Puro")]
    [InlineData("＼", "Sur\\Este")]
    public async Task WildcardsAreLiteral(string term, string onlyMatch)
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        var ids = new Dictionary<string, Guid>();
        foreach (var name in new[] { "Aseo 100% Puro", "Aseo 100 Puro", "Red_Norte", "RedXNorte", "Sur\\Este", "SurEste" })
        {
            ids[name] = Guid.NewGuid();
            await InsertAsync(connection, Tenant, ids[name], name);
        }

        var found = await SearchAsync(lease.Factory, Tenant, term);

        Assert.Equal([ids[onlyMatch]], found);
    }

    // El último es una marca diacrítica suelta: sin tildes queda vacío y el patrón "%%" traería a todos.
    [Theory]
    [InlineData("zzzz")]
    [InlineData("   ")]
    [InlineData("\u0301")]
    [InlineData("a\0b")]
    public async Task ATermThatMatchesNobodyIsEmpty(string term)
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        await InsertAsync(connection, Tenant, Guid.NewGuid(), "Ana Pérez", "Lulo SAS");

        var found = await SearchAsync(lease.Factory, Tenant, term);

        Assert.Empty(found);
    }

    [Fact]
    public async Task OnlyTheTenantsCustomersMatch()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        var own = Guid.NewGuid();
        await InsertAsync(connection, Tenant, own, "Ana Pérez");
        await InsertAsync(connection, OtherTenant, Guid.NewGuid(), "Ana Pérez");

        var found = await SearchAsync(lease.Factory, Tenant, "perez");

        Assert.Equal([own], found);
    }

    [Fact]
    public async Task InactiveCustomersMatchAndAMergedNameDoesNotBringTheSurvivor()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        var inactive = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        var merged = Guid.NewGuid();
        await InsertAsync(connection, Tenant, inactive, "Pedro Inactivo", active: false);
        await InsertAsync(connection, Tenant, survivor, "Marta Nueva");
        await InsertAsync(connection, Tenant, merged, "Marta Vieja", active: false, mergedInto: survivor);

        var foundInactive = await SearchAsync(lease.Factory, Tenant, "inactivo");
        var foundMerged = await SearchAsync(lease.Factory, Tenant, "vieja");

        Assert.Equal([inactive], foundInactive);
        Assert.Equal([merged], foundMerged);
    }

    [Fact]
    public async Task TheSearchUsesBothFoldedIndexes()
    {
        await using var lease = await RentAsync();
        var connection = lease.Database.GetConnectionString();
        await InsertAsync(connection, Tenant, Guid.NewGuid(), "Ana Pérez", "Lulo SAS");

        // Con pocos clientes en el espacio de trabajo el planificador prefiere el índice de tenant_id: hace falta que ese espacio
        // tenga volumen (filas que no coinciden) y estadísticas frescas.
        await ExecuteAsync(
            connection,
            """
            INSERT INTO customers.customers
                (id, tenant_id, name, business_name, is_active, with_retention, vat_surplus, version, created_at, updated_at,
                 completeness)
            SELECT gen_random_uuid(), @tenant, 'Cliente ' || n, 'Empresa ' || n, true, false, false, 1, now(), now(), 'Incomplete'
            FROM generate_series(1, 5000) AS n;
            ANALYZE customers.customers;
            """,
            new NpgsqlParameter("tenant", Tenant));

        // Con pocas filas el planificador prefiere el barrido; apagarlo deja ver si las expresiones son las de los índices.
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(TestContext.Current.CancellationToken);
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", db))
        {
            await off.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var sql = "EXPLAIN " + CustomerNameSearchSql.MatchingIds
            .Replace("{0}", "@tenant", StringComparison.Ordinal)
            .Replace("{1}", "@term", StringComparison.Ordinal);
        await using var explain = new NpgsqlCommand(sql, db);
        explain.Parameters.AddWithValue("tenant", Tenant);
        explain.Parameters.AddWithValue("term", "perez");
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                plan.Add(reader.GetString(0));
            }
        }

        Assert.Contains(plan, line => line.Contains(NameIndex, StringComparison.Ordinal));
        Assert.Contains(plan, line => line.Contains(BusinessNameIndex, StringComparison.Ordinal));
    }

    private static async Task<IReadOnlySet<Guid>> SearchAsync(QepApiFactory factory, Guid tenant, string term)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICustomerRepository>();
        return await repository.SearchIdsByNameOrBusinessNameAsync(tenant, term, TestContext.Current.CancellationToken);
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
