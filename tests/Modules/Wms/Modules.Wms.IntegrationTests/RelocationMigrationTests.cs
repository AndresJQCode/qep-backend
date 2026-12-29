using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Persistence.Migrations;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddRelocationProposals</c> (spec 2026-12-07 §8): su <c>Up</c> sólo crea las dos tablas nuevas con sus
/// <c>CHECK</c>, índices y llaves; no toca nada de lo que ya existía.</summary>
public sealed class RelocationMigrationTests
{
    private static string Constraints(string table) =>
        $"SELECT string_agg(conname, '|' ORDER BY conname) FROM pg_constraint WHERE conrelid = 'wms.{table}'::regclass "
        + "AND contype IN ('c', 'f')";

    private static string DeleteRule(string constraint) =>
        $"SELECT confdeltype::text FROM pg_constraint WHERE conname = '{constraint}'";

    // Host propio: migra la base.
    [Fact]
    public async Task TheUpOnlyCreatesTheTwoTablesWithTheirChecksAndForeignKeys()
    {
        // El Up, operación por operación: sólo crear tablas, índices y llaves, y sólo sobre las dos tablas nuevas.
        string[] tables = ["relocation_proposals", "relocation_moves"];
        var touched = new AddRelocationProposals().UpOperations.Select(operation => operation switch
        {
            CreateTableOperation create => create.Name,
            CreateIndexOperation index => index.Table,
            AddForeignKeyOperation foreignKey => foreignKey.Table,
            _ => operation.GetType().Name,
        }).ToList();
        Assert.All(touched, name => Assert.Contains(name, tables));

        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await ArrangeAsync(database, factory);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrator = context.GetService<IMigrator>();
            var migrations = context.Database.GetMigrations().ToList();
            var target = migrations.Single(m => m.EndsWith("_AddRelocationProposals", StringComparison.Ordinal));

            // El Down quita las dos tablas (sólo corre en un rollback manual) y subir otra vez corre el Up real.
            await migrator.MigrateAsync(migrations[migrations.IndexOf(target) - 1], TestContext.Current.CancellationToken);
            Assert.Null(await ScalarAsync<string>(database, "SELECT to_regclass('wms.relocation_proposals')::text"));
            Assert.Null(await ScalarAsync<string>(database, "SELECT to_regclass('wms.relocation_moves')::text"));
            await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            "CK_relocation_proposals_max_moves|CK_relocation_proposals_objective|CK_relocation_proposals_origin|"
            + "CK_relocation_proposals_resolved|CK_relocation_proposals_scope|CK_relocation_proposals_status|"
            + "FK_relocation_proposals_warehouse",
            await ScalarAsync<string>(database, Constraints("relocation_proposals")));
        Assert.Equal(
            "CK_relocation_moves_rejection|FK_relocation_moves_proposal",
            await ScalarAsync<string>(database, Constraints("relocation_moves")));
        Assert.Equal("r", await ScalarAsync<string>(database, DeleteRule("FK_relocation_proposals_warehouse")));
        Assert.Equal("c", await ScalarAsync<string>(database, DeleteRule("FK_relocation_moves_proposal")));
        Assert.Equal(
            "true",
            await ScalarAsync<string>(
                database, "SELECT indisunique::text FROM pg_index WHERE indexrelid = 'wms.\"IX_relocation_moves_ordinal\"'::regclass"));
        Assert.Contains(
            "created_at DESC",
            await ScalarAsync<string>(database, "SELECT indexdef FROM pg_indexes WHERE indexname = 'IX_relocation_proposals_warehouse'"));
    }
}
