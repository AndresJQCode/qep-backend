using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Antes de retirar la clave <c>siigo</c> (tarjeta 511, CA-2), la migración <c>CompleteInvoicingForSiigoTenants</c> le da
/// <c>invoicing</c> al tenant que haya recibido <c>siigo</c> después de <c>AddInvoicingModuleKey</c>, y aborta si alguno tiene
/// <c>siigo</c> prendido con <c>invoicing</c> apagado: perdería la facturación electrónica sin que nadie lo decidiera.
/// </summary>
public sealed class CompleteInvoicingForSiigoTenantsMigrationTests
{
    private const string BeforeCompletion = "20261223175205_AddTenantDeletionOutboxPurge";

    private const string SiigoOn = "01900000-0000-7000-8000-00000000f101";
    private const string SiigoOff = "01900000-0000-7000-8000-00000000f102";
    private const string WithoutSiigo = "01900000-0000-7000-8000-00000000f103";

    private static readonly string TenantsSql = $"""
        INSERT INTO tenancy.tenants (
            id, slug, status, display_name, default_culture, time_zone, date_format,
            owner_membership_id, version, created_at, updated_at)
        VALUES
            ('{SiigoOn}', 'cafe-la-montana', 'Active', 'Café La Montaña', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f111', 1, now(), now()),
            ('{SiigoOff}', 'distribuidora-norte', 'Active', 'Distribuidora Norte', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f112', 1, now(), now()),
            ('{WithoutSiigo}', 'sin-facturacion', 'Active', 'Sin Facturación', 'es-CO', 'America/Bogota',
             'yyyy-MM-dd', '01900000-0000-7000-8000-00000000f113', 1, now(), now());
        """;

    [Fact]
    public async Task ATenantWithSiigoAndNoInvoicingRowGetsItWithTheSameStatus()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = await MigrateBeforeAsync(context);
        await ExecuteAsync(connectionString, TenantsSql + $"""
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, hidden_in_menu)
            VALUES
                ('{SiigoOn}', 'siigo', now(), 'manual', 'active', true),
                ('{SiigoOff}', 'siigo', now(), 'manual', 'inactive', false),
                ('{WithoutSiigo}', 'orders', now(), 'manual', 'active', false);
            """);
        var siigoBefore = await RowsAsync(connectionString, "module_key = 'siigo'");

        await MigrateToCompletionAsync(context, migrator);

        Assert.Equal(
            [
                (SiigoOn, "backfill", "active", true),
                (SiigoOff, "backfill", "inactive", false),
            ],
            await InvoicingRowsAsync(connectionString));
        Assert.Equal(siigoBefore, await RowsAsync(connectionString, "module_key = 'siigo'"));
    }

    [Fact]
    public async Task ATenantWithSiigoOnAndInvoicingOffAbortsWithoutChangingAnything()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = await MigrateBeforeAsync(context);
        await ExecuteAsync(connectionString, TenantsSql + $"""
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, hidden_in_menu)
            VALUES
                ('{SiigoOn}', 'siigo', now(), 'manual', 'active', false),
                ('{SiigoOn}', 'invoicing', now(), 'manual', 'inactive', false),
                ('{SiigoOff}', 'siigo', now(), 'manual', 'active', false);
            """);
        var before = await RowsAsync(connectionString, "true");

        var error = await Assert.ThrowsAsync<PostgresException>(() => MigrateToCompletionAsync(context, migrator));

        Assert.Contains("Hay 1 ", error.MessageText, StringComparison.Ordinal);
        Assert.Equal(before, await RowsAsync(connectionString, "true"));
        Assert.DoesNotContain(
            await context.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken),
            id => id.EndsWith("_CompleteInvoicingForSiigoTenants", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATenantThatAlreadyHasInvoicingKeepsItsRow()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = await MigrateBeforeAsync(context);
        await ExecuteAsync(connectionString, TenantsSql + $"""
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, status_changed_at, hidden_in_menu)
            VALUES
                ('{SiigoOn}', 'siigo', now(), 'manual', 'active', now(), true),
                ('{SiigoOn}', 'invoicing', '2026-01-02T03:04:05Z', 'manual', 'active', '2026-01-03T03:04:05Z', false),
                ('{SiigoOff}', 'siigo', now(), 'manual', 'inactive', now(), false),
                ('{SiigoOff}', 'invoicing', '2026-01-04T03:04:05Z', 'manual', 'active', '2026-01-05T03:04:05Z', false);
            """);
        var before = await RowsAsync(connectionString, "true");

        await MigrateToCompletionAsync(context, migrator);

        Assert.Equal(before, await RowsAsync(connectionString, "true"));
    }

    // Al operador se le rechaza cambiar los módulos de una empresa con la eliminación abierta (también si falló): si la guarda la
    // contara, nadie podría destrabar el despliegue.
    [Theory]
    [InlineData("Running")]
    [InlineData("Failed")]
    public async Task ATenantBeingDeletedDoesNotAbortAndKeepsItsInvoicingOff(string deletionStatus)
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = await MigrateBeforeAsync(context);
        await ExecuteAsync(connectionString, TenantsSql + SwitchedOffInvoicingSql + DeletionSql(deletionStatus));
        var before = await RowsAsync(connectionString, "true");

        await MigrateToCompletionAsync(context, migrator);

        Assert.Equal(before, await RowsAsync(connectionString, "true"));
    }

    [Fact]
    public async Task ATenantWithACompletedDeletionStillAborts()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = await MigrateBeforeAsync(context);
        await ExecuteAsync(connectionString, TenantsSql + SwitchedOffInvoicingSql + DeletionSql("Completed"));

        var error = await Assert.ThrowsAsync<PostgresException>(() => MigrateToCompletionAsync(context, migrator));

        Assert.Contains("Hay 1 ", error.MessageText, StringComparison.Ordinal);
    }

    private static readonly string SwitchedOffInvoicingSql = $"""
        INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, hidden_in_menu)
        VALUES
            ('{SiigoOn}', 'siigo', now(), 'manual', 'active', false),
            ('{SiigoOn}', 'invoicing', now(), 'manual', 'inactive', false);
        """;

    private static string DeletionSql(string status) => $"""
        INSERT INTO tenancy.tenant_deletions (id, tenant_id, slug, display_name, requested_by, requested_at, status, attempts)
        VALUES (gen_random_uuid(), '{SiigoOn}', 'cafe-la-montana', 'Café La Montaña', gen_random_uuid(), now(), '{status}', 0);
        """;

    private static async Task<IMigrator> MigrateBeforeAsync(TenancyDbContext context)
    {
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeCompletion, TestContext.Current.CancellationToken);
        return migrator;
    }

    private static Task MigrateToCompletionAsync(TenancyDbContext context, IMigrator migrator) =>
        migrator.MigrateAsync(
            context.Database.GetMigrations()
                .Single(id => id.EndsWith("_CompleteInvoicingForSiigoTenants", StringComparison.Ordinal)),
            TestContext.Current.CancellationToken);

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

    // La fila entera como texto: cualquier columna que cambie se ve.
    private static Task<List<string>> RowsAsync(string connectionString, string where) =>
        QueryAsync(
            connectionString,
            $"SELECT m::text FROM tenancy.tenant_modules m WHERE {where} ORDER BY tenant_id, module_key",
            reader => reader.GetString(0));

    private static Task<List<(string Tenant, string Source, string Status, bool Hidden)>> InvoicingRowsAsync(
        string connectionString) =>
        QueryAsync(
            connectionString,
            "SELECT tenant_id::text, source, status, hidden_in_menu FROM tenancy.tenant_modules " +
            "WHERE module_key = 'invoicing' ORDER BY tenant_id",
            reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));

    private static async Task<List<T>> QueryAsync<T>(string connectionString, string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(read(reader));
        }

        return rows;
    }
}
