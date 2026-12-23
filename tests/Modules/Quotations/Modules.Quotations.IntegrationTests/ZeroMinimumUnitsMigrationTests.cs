using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AllowZeroMinimumUnits</c> (tarjeta 608): el <c>Up</c> sólo cambia el CHECK de <c>minimum_units</c> a <c>&gt;= 0</c>; la
/// fila que ya existía queda idéntica. El <c>Down</c> sube los ceros a 1 antes de volver a <c>&gt;= 1</c>.
/// </summary>
public sealed class ZeroMinimumUnitsMigrationTests
{
    private const string LastMigrationBeforeZero = "AddOrderDeletedAt";

    private const string TenantId = "01900000-0000-7000-8000-000000009a01";

    [Fact]
    public async Task TheZeroMinimumUnitsMigrationKeepsRowsAndAcceptsZero()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeZero}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(
            connectionString,
            $"INSERT INTO quotations.tenant_quotation_settings (tenant_id, minimum_units) VALUES ('{TenantId}', 6)");
        const string snapshot = "SELECT to_jsonb(s)::text FROM quotations.tenant_quotation_settings s";
        var before = await ScalarAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ScalarAsync(connectionString, snapshot));
        await ExecuteAsync(connectionString, "UPDATE quotations.tenant_quotation_settings SET minimum_units = 0");
        var negative = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString, "UPDATE quotations.tenant_quotation_settings SET minimum_units = -1"));
        Assert.Equal("CK_tenant_quotation_settings_minimum_units", negative.ConstraintName);

        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);

        Assert.Equal(
            "1",
            await ScalarAsync(
                connectionString, "SELECT minimum_units::text FROM quotations.tenant_quotation_settings"));
    }

    private static QuotationsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<QuotationsDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "quotations"))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }
}
