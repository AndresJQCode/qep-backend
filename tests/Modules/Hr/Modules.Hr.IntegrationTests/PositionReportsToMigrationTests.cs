using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Infrastructure.Persistence;
using Npgsql;
using static Modules.Hr.IntegrationTests.HrApiHarness;

namespace Modules.Hr.IntegrationTests;

/// <summary>AddPositionReportsTo (tarjeta 963): los cargos que ya existen quedan sin jefe y no cambia nada más de ellos.</summary>
public sealed class PositionReportsToMigrationTests
{
    private const string LastMigrationBeforeReportsTo = "20261230190304_AddEmployeeResume";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMigrationKeepsEveryPositionWithoutABoss()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<HrDbContext>();
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(LastMigrationBeforeReportsTo, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO hr.positions " +
            "(id, tenant_id, name, normalized_name, exam_frequency_months, archived_at, version, created_at, updated_at) " +
            "VALUES (gen_random_uuid(), @tenant, 'Analista', 'analista', 12, NULL, 3, now(), now()), " +
            "(gen_random_uuid(), @tenant, 'Coordinador', 'coordinador', NULL, '2026-11-01T00:00:00Z', 2, now(), now())",
            connection))
        {
            insert.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await migrator.MigrateAsync(null, Ct);

        var rows = new List<(string Name, int? Frequency, DateTime? ArchivedAt, long Version, bool NoBoss)>();
        await using (var select = new NpgsqlCommand(
            "SELECT name, exam_frequency_months, archived_at, version, reports_to_id IS NULL FROM hr.positions " +
            "WHERE tenant_id = @tenant ORDER BY name",
            connection))
        {
            select.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            await using var reader = await select.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                    reader.GetInt64(3),
                    reader.GetBoolean(4)));
            }
        }

        Assert.Equal(
            [
                ("Analista", (int?)12, (DateTime?)null, 3L, true),
                ("Coordinador", null, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), 2L, true),
            ],
            rows);
    }
}
