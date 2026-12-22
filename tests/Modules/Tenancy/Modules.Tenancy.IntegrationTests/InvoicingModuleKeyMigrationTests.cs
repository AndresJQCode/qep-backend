using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La clave de módulo <c>invoicing</c> (spec 2026-12-15, CA-1): la migración <c>AddInvoicingModuleKey</c> ensancha el <c>CHECK</c> y
/// le da <c>invoicing</c> a todo tenant que ya tenía <c>siigo</c>, con su mismo estado, para que nadie pierda acceso al módulo nuevo.
/// Migra sólo Tenancy con <see cref="IMigrator"/>, mismo patrón que <c>TenantModulesMigrationTests</c>.
/// </summary>
public sealed class InvoicingModuleKeyMigrationTests
{
    private const string BeforeInvoicing = "20261212223627_AddTenantCompanyColors";
    private const string AddInvoicingModuleKey = "20261215165749_AddInvoicingModuleKey";

    private const string TenantWithSiigoActive = "01900000-0000-7000-8000-00000000f001";
    private const string TenantWithSiigoInactive = "01900000-0000-7000-8000-00000000f002";
    private const string TenantWithoutSiigo = "01900000-0000-7000-8000-00000000f003";

    // Tres tenants del estado anterior a la migración: A con siigo activo (y oculto en el menú), B con siigo apagado, C sin siigo.
    private static readonly string SeedSql = $"""
        INSERT INTO tenancy.tenants (
            id, slug, status, display_name, default_culture, time_zone, date_format,
            owner_membership_id, version, created_at, updated_at)
        VALUES
            ('{TenantWithSiigoActive}', 'cafe-la-montana', 'Active', 'Café La Montaña', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f011', 1, now(), now()),
            ('{TenantWithSiigoInactive}', 'distribuidora-norte', 'Active', 'Distribuidora Norte', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f012', 1, now(), now()),
            ('{TenantWithoutSiigo}', 'sin-facturacion', 'Active', 'Sin Facturación', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f013', 1, now(), now());

        INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, hidden_in_menu)
        VALUES
            ('{TenantWithSiigoActive}', 'orders', now(), 'manual', 'active', false),
            ('{TenantWithSiigoActive}', 'siigo', now(), 'manual', 'active', true),
            ('{TenantWithSiigoInactive}', 'orders', now(), 'manual', 'active', false),
            ('{TenantWithSiigoInactive}', 'siigo', now(), 'manual', 'inactive', false),
            ('{TenantWithoutSiigo}', 'orders', now(), 'manual', 'active', false);
        """;

    [Fact]
    public async Task EveryTenantWithSiigoGetsInvoicingWithTheSameStatus()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, SeedSql);

        await migrator.MigrateAsync(AddInvoicingModuleKey, TestContext.Current.CancellationToken);

        Assert.Equal(
            [("active", "backfill", true)],
            await InvoicingRowsAsync(connectionString, TenantWithSiigoActive));
        Assert.Equal(
            [("inactive", "backfill", false)],
            await InvoicingRowsAsync(connectionString, TenantWithSiigoInactive));
        Assert.Empty(await InvoicingRowsAsync(connectionString, TenantWithoutSiigo));

        // Correrla otra vez (el Down y el Up de nuevo, o un reintento del despliegue) no duplica ni pisa nada.
        await ExecuteAsync(connectionString, "UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE module_key = 'invoicing' AND tenant_id = '" + TenantWithSiigoActive + "';");
        await ExecuteAsync(connectionString, InvoicingBackfillSql);
        Assert.Equal(
            [("inactive", "backfill", true)],
            await InvoicingRowsAsync(connectionString, TenantWithSiigoActive));
        Assert.Equal(
            2L,
            await CountAsync(connectionString, "SELECT count(*) FROM tenancy.tenant_modules WHERE module_key = 'invoicing'"));
    }

    [Fact]
    public async Task RevertingRemovesTheInvoicingRows()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, SeedSql);
        var before = await ModulesAsync(connectionString);
        await migrator.MigrateAsync(AddInvoicingModuleKey, TestContext.Current.CancellationToken);

        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ModulesAsync(connectionString));
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source) VALUES ('{TenantWithoutSiigo}', 'invoicing', now(), 'manual');"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    // Las tablas de Siigo que mira la guarda, con las columnas que lee. Tenancy migra sola en estas pruebas.
    private const string SiigoTablesSql = """
        CREATE SCHEMA siigo;
        CREATE TABLE siigo.invoice_batch_items (status text NOT NULL);
        CREATE TABLE siigo.invoices (status text NOT NULL, unanswered_at timestamptz, error_code text);
        """;

    [Theory]
    [InlineData("INSERT INTO siigo.invoice_batch_items VALUES ('Pending');", "1 pedidos de tandas")]
    [InlineData("INSERT INTO siigo.invoice_batch_items VALUES ('Sending');", "1 pedidos de tandas")]
    [InlineData("INSERT INTO siigo.invoices VALUES ('Pending', NULL, 'siigo.invoice.timeout');", "1 facturas Pending")]
    public async Task UnfinishedInvoicingAbortsBeforeChangingAnything(string unfinishedSql, string expectedMessage)
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, SeedSql + SiigoTablesSql + unfinishedSql);
        var before = await ModulesAsync(connectionString);

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            migrator.MigrateAsync(AddInvoicingModuleKey, TestContext.Current.CancellationToken));

        // Sin filas `invoicing` ni historial, la versión anterior puede volver a subir sin un rollback.
        Assert.Contains(expectedMessage, error.MessageText, StringComparison.Ordinal);
        Assert.Equal(before, await ModulesAsync(connectionString));
        Assert.DoesNotContain(
            AddInvoicingModuleKey,
            await context.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FinishedInvoicingDoesNotStopTheMigration()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, SeedSql + SiigoTablesSql + """
            INSERT INTO siigo.invoice_batch_items VALUES ('Invoiced');
            INSERT INTO siigo.invoices VALUES ('Pending', now(), 'siigo.invoice.timeout'), ('Stamped', NULL, NULL);
            """);

        await migrator.MigrateAsync(AddInvoicingModuleKey, TestContext.Current.CancellationToken);

        Assert.Equal(
            2L,
            await CountAsync(connectionString, "SELECT count(*) FROM tenancy.tenant_modules WHERE module_key = 'invoicing'"));
    }

    // El mismo INSERT de la migración, para correrlo una segunda vez sobre la base ya migrada.
    private const string InvoicingBackfillSql = """
        INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, status_changed_at, hidden_in_menu)
        SELECT tenant_id, 'invoicing', now(), 'backfill', status, now(), hidden_in_menu
        FROM tenancy.tenant_modules
        WHERE module_key = 'siigo'
        ON CONFLICT DO NOTHING;
        """;

    private static TenancyDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<TenancyDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "platform"))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task<List<(string Status, string Source, bool Hidden)>> InvoicingRowsAsync(
        string connectionString, string tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT status, source, hidden_in_menu FROM tenancy.tenant_modules WHERE tenant_id = '{tenantId}' AND module_key = 'invoicing'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<(string, string, bool)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
        }

        return rows;
    }

    private static async Task<List<(string Tenant, string Key, string Status)>> ModulesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT tenant_id::text, module_key, status FROM tenancy.tenant_modules ORDER BY tenant_id, module_key",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<(string, string, string)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }
}
