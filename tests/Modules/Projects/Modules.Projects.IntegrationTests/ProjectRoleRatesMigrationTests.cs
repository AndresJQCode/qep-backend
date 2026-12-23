using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>AddRoleRateCurrency (spec 2026-12-22, tarjeta 713), A-6: la migración agrega las dos columnas y escribe en <c>currency</c> la moneda de cada empresa
/// <b>sólo donde está en <c>NULL</c></b>; ni <c>hourly_rate</c> ni ningún otro valor guardado cambia. Parte de la migración anterior, siembra dos empresas
/// con monedas distintas (la de Proyectos lee <c>tenancy.tenants.default_currency</c> por nombre) y aplica la nueva.</summary>
public sealed class ProjectRoleRatesMigrationTests
{
    private const string LastMigrationBeforeTheRates = "20261223012307_AddTimeEntryBilling";

    private const string PesoTenant = "01900000-0000-7000-8000-0000000000f1";
    private const string DollarTenant = "01900000-0000-7000-8000-0000000000f2";
    private const string UnknownTenant = "01900000-0000-7000-8000-0000000000f3";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string[]> RowsAsync(NpgsqlConnection connection, string sql)
    {
        var rows = new List<string>();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return [.. rows];
    }

    [Fact]
    public async Task TheMigrationWritesEachTenantCurrencyAndLeavesEveryRateAndOtherValueAsItWas()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, PesoTenant);
        await SeedTenantAsync(factory, DollarTenant);
        await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET default_currency = 'USD' WHERE id = '{DollarTenant}'");
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheRates, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        // Antes de la migración las columnas no existen: lo que hay es lo que escribía el binario viejo.
        Assert.Equal(
            "0",
            (await RowsAsync(connection, "SELECT count(*)::text FROM information_schema.columns WHERE table_schema = 'projects' AND table_name = 'roles' AND column_name IN ('currency', 'other_rates')"))[0]);
        await ExecuteAsync(
            connection,
            $"""
             INSERT INTO projects.roles (id, tenant_id, name, hourly_rate, is_archived, position, created_at, updated_at) VALUES
                 ('01900000-0000-7000-8000-000000000a81', '{PesoTenant}', 'Desarrollo', 120000, false, 1, '2026-12-01T10:00:00Z', '2026-12-02T10:00:00Z'),
                 ('01900000-0000-7000-8000-000000000a82', '{PesoTenant}', 'Diseño', 80000.50, true, 2, '2026-12-01T10:00:00Z', '2026-12-02T10:00:00Z'),
                 ('01900000-0000-7000-8000-000000000a83', '{DollarTenant}', 'Desarrollo', 35, false, 1, '2026-12-01T10:00:00Z', '2026-12-02T10:00:00Z'),
                 ('01900000-0000-7000-8000-000000000a84', '{UnknownTenant}', 'Huérfano', 0, false, 1, '2026-12-01T10:00:00Z', '2026-12-02T10:00:00Z')
             """);

        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(
            [
                "a81|COP|120000.00|{}|Desarrollo|false|1|2026-12-02T10:00:00",
                "a82|COP|80000.50|{}|Diseño|true|2|2026-12-02T10:00:00",
                "a83|USD|35.00|{}|Desarrollo|false|1|2026-12-02T10:00:00",
                // Una empresa que no está en tenancy.tenants no tiene moneda que escribir: queda NULL y se lee en la de su empresa.
                "a84|-|0.00|{}|Huérfano|false|1|2026-12-02T10:00:00",
            ],
            await RowsAsync(
                connection,
                """
                SELECT right(id::text, 3) || '|' || coalesce(currency, '-') || '|' || hourly_rate::text || '|' || other_rates::text || '|' || name || '|'
                    || is_archived::text || '|' || position::text || '|' || to_char(updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS')
                FROM projects.roles ORDER BY right(id::text, 3)
                """));
    }

    // El Down sólo corre en un rollback manual y quita las columnas; el Up siguiente las vuelve a crear y a llenar desde la empresa.
    [Fact]
    public async Task ARollbackAndAReapplyLeaveTheRolesFilledAgainFromTheTenantCurrency()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, PesoTenant);
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheRates, Ct);
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await ExecuteAsync(
            connection,
            $"""
             INSERT INTO projects.roles (id, tenant_id, name, hourly_rate, is_archived, position, created_at, updated_at)
             VALUES ('01900000-0000-7000-8000-000000000a85', '{PesoTenant}', 'Desarrollo', 120000, false, 1, now(), now())
             """);
        await migrator.MigrateAsync(null, Ct);
        // Alguien escribió otra moneda y otras tarifas después de la migración: el rollback las quita junto con las columnas.
        await ExecuteAsync(
            connection,
            "UPDATE projects.roles SET currency = 'EUR', other_rates = '{\"USD\": 35}'::jsonb WHERE id = '01900000-0000-7000-8000-000000000a85'");

        await migrator.MigrateAsync(LastMigrationBeforeTheRates, Ct);
        await migrator.MigrateAsync(null, Ct);

        Assert.Equal(
            ["COP|120000.00|{}"],
            await RowsAsync(connection, "SELECT currency || '|' || hourly_rate::text || '|' || other_rates::text FROM projects.roles WHERE id = '01900000-0000-7000-8000-000000000a85'"));
    }
}
