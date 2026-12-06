using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La tabla <c>tenancy.tenant_modules</c> (spec 2026-10-07, «Tabla y migración»): el backfill de la
/// misma migración, el <c>CHECK</c> y el adaptador <c>ITenantModules</c>. Migra sólo Tenancy con
/// <see cref="IMigrator"/>, mismo patrón que <c>AuthorizationPermissionsMigrationTests</c>.
/// </summary>
public sealed class TenantModulesMigrationTests
{
    private const string AddMembershipAdvisorCode = "20260924152521_AddMembershipAdvisorCode";
    private const string AddTenantModules = "20261007081219_AddTenantModules";
    private const string LegacyTenantId = "01900000-0000-7000-8000-00000000e001";

    // Columnas de tenancy.tenants en AddMembershipAdvisorCode (TenancyDbContextModelSnapshot.cs);
    // owner_membership_id es NOT NULL desde RequireTenantOwnerMembership y no tiene FK.
    private const string LegacyTenantSql = $"""
        INSERT INTO tenancy.tenants (
            id, slug, status, display_name, default_culture, time_zone, date_format,
            owner_membership_id, version, created_at, updated_at)
        VALUES (
            '{LegacyTenantId}', 'backfill-test', 'Active', 'Backfill Test', 'es-CO', 'America/Bogota',
            'yyyy-MM-dd', '01900000-0000-7000-8000-00000000e002', 1, now(), now());
        """;

    [Fact]
    public async Task AnExistingTenantKeepsTheSixModulesOfToday()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(AddMembershipAdvisorCode, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, LegacyTenantSql);

        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                ("catalog", "backfill"), ("companies", "backfill"), ("customers", "backfill"),
                ("orders", "backfill"), ("quotations", "backfill"), ("reporting", "backfill"),
            ],
            await RowsAsync(connectionString, LegacyTenantId));
    }

    [Fact]
    public async Task TheCheckRejectsAnUnknownKey()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        await context.GetService<IMigrator>().MigrateAsync(
            AddMembershipAdvisorCode, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, LegacyTenantSql);
        await context.GetService<IMigrator>().MigrateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
            VALUES ('{LegacyTenantId}', 'inventory', now(), 'manual');
            """));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    // El adaptador: null para un tenant sin fila en tenancy.tenants (el simulado por el stub) y
    // los efectivos para uno que existe, con las claves ya tipadas por la conversión de EF.
    [Fact]
    public async Task FindAsyncDistinguishesAMissingTenantFromOneWithModules()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(
                AddMembershipAdvisorCode, TestContext.Current.CancellationToken);
            await ExecuteAsync(connectionString, LegacyTenantSql);
            await context.GetService<IMigrator>().MigrateAsync(
                cancellationToken: TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(
            connectionString,
            $"DELETE FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'customers';");

        await using var provider = TenancyServices(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var modules = scope.ServiceProvider.GetRequiredService<ITenantModules>();

        Assert.Null(await modules.FindAsync(Guid.CreateVersion7(), TestContext.Current.CancellationToken));
        var set = await modules.FindAsync(Guid.Parse(LegacyTenantId), TestContext.Current.CancellationToken);
        Assert.NotNull(set);
        Assert.False(set.IsContracted(TenantModuleKeys.Customers));
        Assert.False(set.IsEnabled(TenantModuleKeys.Quotations));
        Assert.True(set.IsEnabled(TenantModuleKeys.Catalog));
        Assert.Equal([TenantModuleKeys.Customers], set.MissingDependencies(TenantModuleKeys.Orders));
    }

    private static async Task<string> MigratedWithLegacyTenantAsync(TestDatabase database, string target)
    {
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(AddMembershipAdvisorCode, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, LegacyTenantSql);
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        return connectionString;
    }

    // Spec 2026-10-08 §7: las filas existentes quedan activas desde su enabled_at.
    [Fact]
    public async Task ExistingRowsStayActiveSinceTheirEnabledAt()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await ExecuteAsync(connectionString, "UPDATE tenancy.tenant_modules SET enabled_at = '2026-08-12T13:30:00Z';");
        await using var context = NewContext(connectionString);

        await context.GetService<IMigrator>().MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(6L, await ScalarAsync<long>(connectionString,
            $"SELECT count(*) FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND status = 'active' AND status_changed_at = '2026-08-12T13:30:00Z'"));
    }

    // §3: un pod viejo, el signup y el SQL manual insertan sin las columnas nuevas.
    [Fact]
    public async Task AnInsertWithoutStatusGetsTheDefaults()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(connectionString,
            $"INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source) VALUES ('{LegacyTenantId}', 'pos', now(), 'manual');");

        Assert.Equal("active", await ScalarAsync<string>(connectionString,
            $"SELECT status FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'pos'"));
        Assert.Equal(1L, await ScalarAsync<long>(connectionString,
            $"SELECT count(*) FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'pos' AND status_changed_at IS NOT NULL"));
    }

    // Spec 2026-12-05: la migración es aditiva. Las filas existentes quedan en false y un insert sin la columna (pod viejo) también.
    [Fact]
    public async Task HiddenInMenuIsAnAdditiveColumnThatDefaultsToFalse()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(connectionString,
            $"INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source) VALUES ('{LegacyTenantId}', 'pos', now(), 'manual');");

        Assert.Equal(7L, await ScalarAsync<long>(connectionString,
            $"SELECT count(*) FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND hidden_in_menu = false"));
        Assert.Equal("NO", await ScalarAsync<string>(connectionString,
            "SELECT is_nullable FROM information_schema.columns WHERE table_schema = 'tenancy' AND table_name = 'tenant_modules' AND column_name = 'hidden_in_menu'"));
    }

    [Theory]
    [InlineData("UPDATE tenancy.tenant_modules SET status = 'read_only';")]
    [InlineData("INSERT INTO tenancy.tenant_changes (id, tenant_id, batch_id, kind, module_key, to_status, reason, actor_user_id, occurred_at) VALUES (gen_random_uuid(), '01900000-0000-7000-8000-00000000e001', gen_random_uuid(), 'tenant_status', 'pos', 'Suspended', 'nonpayment', gen_random_uuid(), now());")]
    [InlineData("INSERT INTO tenancy.tenant_changes (id, tenant_id, batch_id, kind, module_key, to_status, reason, actor_user_id, occurred_at) VALUES (gen_random_uuid(), '01900000-0000-7000-8000-00000000e001', gen_random_uuid(), 'module', NULL, 'active', 'contract', gen_random_uuid(), now());")]
    [InlineData("INSERT INTO tenancy.tenant_changes (id, tenant_id, batch_id, kind, module_key, to_status, reason, actor_user_id, occurred_at) VALUES (gen_random_uuid(), '01900000-0000-7000-8000-00000000e001', gen_random_uuid(), 'module', 'pos', 'active', 'refund', gen_random_uuid(), now());")]
    [InlineData("INSERT INTO tenancy.tenant_changes (id, tenant_id, batch_id, kind, module_key, to_status, reason, actor_user_id, occurred_at) VALUES (gen_random_uuid(), '01900000-0000-7000-8000-00000000e001', gen_random_uuid(), 'plan', NULL, 'active', 'contract', gen_random_uuid(), now());")]
    [InlineData("UPDATE tenancy.tenant_modules SET source = 'bogus';")]
    public async Task TheChecksRejectWhatTheSpecForbids(string sql)
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connectionString, sql));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    // §3: contratado = fila activa. TenantModuleSet.FromStored y lo de encima no cambian.
    [Fact]
    public async Task FindAsyncIgnoresInactiveRows()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(connectionString,
            $"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'customers';");

        await using var provider = TenancyServices(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var set = await scope.ServiceProvider.GetRequiredService<ITenantModules>()
            .FindAsync(Guid.Parse(LegacyTenantId), TestContext.Current.CancellationToken);
        Assert.NotNull(set);
        Assert.False(set.IsContracted(TenantModuleKeys.Customers));
        Assert.Equal([TenantModuleKeys.Customers], set.MissingDependencies(TenantModuleKeys.Orders));
    }

    // §7: Down borra las inactivas (antes, inactivo = sin fila) y pasa operator a manual.
    [Fact]
    public async Task DownDropsInactiveRowsAndTurnsOperatorIntoManual()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = await MigratedWithLegacyTenantAsync(database, AddTenantModules);
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, $"""
            UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'reporting';
            INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source) VALUES ('{LegacyTenantId}', 'pos', now(), 'operator');
            """);

        await migrator.MigrateAsync(AddTenantModules, TestContext.Current.CancellationToken);

        Assert.Equal(0L, await ScalarAsync<long>(connectionString,
            $"SELECT count(*) FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'reporting'"));
        Assert.Equal("manual", await ScalarAsync<string>(connectionString,
            $"SELECT source FROM tenancy.tenant_modules WHERE tenant_id = '{LegacyTenantId}' AND module_key = 'pos'"));
        Assert.Equal(0L, await ScalarAsync<long>(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'tenancy' AND table_name = 'tenant_changes'"));
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static ServiceProvider TenancyServices(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:QepDatabase"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddTenancyInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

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

    private static async Task<List<(string Key, string Source)>> RowsAsync(string connectionString, string tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT module_key, source FROM tenancy.tenant_modules WHERE tenant_id = '{tenantId}' ORDER BY module_key",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<(string, string)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }
}
