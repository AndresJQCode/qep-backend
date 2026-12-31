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

/// <summary>La migración <c>AddIntelligenceAiRequests</c> (spec 2026-12-07 de la reubicación asistida por IA, §7.6): su <c>Up</c> es
/// sólo expansión. Crea el registro, suma dos columnas nulables y ensancha el <c>CHECK</c> del origen; no borra ni pisa nada.</summary>
public sealed class IntelligenceAiMigrationTests
{
    private const string Log = "intelligence_ai_requests";

    private const string Proposals = "relocation_proposals";

    private static string Constraints(string table) =>
        $"SELECT string_agg(conname, '|' ORDER BY conname) FROM pg_constraint WHERE conrelid = 'wms.{table}'::regclass "
        + "AND contype IN ('c', 'f')";

    private static string Definition(string constraint) =>
        $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = '{constraint}'";

    // Host propio: migra la base.
    [Fact]
    public async Task TheUpOnlyAddsTheLogNullableColumnsAndWidensTheOriginCheck()
    {
        // El Up, operación por operación. El único Drop es el del CHECK de origen, que vuelve a ponerse más amplio.
        var touched = new AddIntelligenceAiRequests().UpOperations.Select(operation => operation switch
        {
            CreateTableOperation create => $"CreateTable {create.Name}",
            CreateIndexOperation index => $"CreateIndex {index.Table}",
            AddForeignKeyOperation foreignKey => $"AddForeignKey {foreignKey.Table}",
            AddColumnOperation { IsNullable: true } column => $"AddColumn {column.Table}.{column.Name}",
            DropCheckConstraintOperation drop => $"DropCheck {drop.Name}",
            AddCheckConstraintOperation add => $"AddCheck {add.Name}",
            _ => operation.GetType().Name,
        }).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            [
                "AddCheck CK_relocation_proposals_ai",
                "AddCheck CK_relocation_proposals_origin",
                "AddColumn relocation_proposals.ai_explanation",
                "AddColumn relocation_proposals.ai_request_id",
                $"AddForeignKey {Log}",
                $"CreateIndex {Log}",
                $"CreateIndex {Log}",
                $"CreateTable {Log}",
                "DropCheck CK_relocation_proposals_origin",
            ],
            touched);

        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var proposalId = Guid.CreateVersion7();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrator = context.GetService<IMigrator>();
            var migrations = context.Database.GetMigrations().ToList();
            var target = migrations.Single(m => m.EndsWith("_AddIntelligenceAiRequests", StringComparison.Ordinal));

            // El Down (sólo en un rollback manual) deja el esquema anterior; allí se siembra una propuesta como las que ya existen.
            await migrator.MigrateAsync(migrations[migrations.IndexOf(target) - 1], TestContext.Current.CancellationToken);
            Assert.Null(await ScalarAsync<string>(database, $"SELECT to_regclass('wms.{Log}')::text"));
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.relocation_proposals
                    (id, tenant_id, warehouse_id, status, origin, objective, scope, max_moves, rules, based_on_profile_version,
                     layout_version, window_from, window_to, window_days, travel_origin, before, after, valid_count, created_by,
                     created_at, expires_at, version)
                VALUES
                    (@id, @tenant, @warehouse, 'Draft', 'Rules', 'Balance', 'All', 5, '{}', 1, 1, now(), now(), 0, 'Dock', '{}', '{}',
                     0, gen_random_uuid(), now(), now(), 1)
                """,
                ("id", proposalId), ("tenant", s.TenantId), ("warehouse", s.WarehouseId));

            await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        }

        // La fila de antes sigue igual, con las columnas nuevas en NULL.
        Assert.Equal(
            "Rules|Draft|true",
            await ScalarAsync<string>(
                database,
                "SELECT origin || '|' || status || '|' || (ai_explanation IS NULL AND ai_request_id IS NULL)::text "
                + "FROM wms.relocation_proposals WHERE id = @id",
                ("id", proposalId)));

        Assert.Equal(
            "CK_intelligence_ai_requests_answer|CK_intelligence_ai_requests_completed|CK_intelligence_ai_requests_kind|"
            + "CK_intelligence_ai_requests_proposal|CK_intelligence_ai_requests_question|CK_intelligence_ai_requests_status|"
            + "FK_intelligence_ai_requests_warehouse",
            await ScalarAsync<string>(database, Constraints(Log)));
        Assert.Equal(
            "CK_relocation_proposals_ai|CK_relocation_proposals_max_moves|CK_relocation_proposals_objective|"
            + "CK_relocation_proposals_origin|CK_relocation_proposals_resolved|CK_relocation_proposals_scope|"
            + "CK_relocation_proposals_status|FK_relocation_proposals_warehouse",
            await ScalarAsync<string>(database, Constraints(Proposals)));
        Assert.Contains("AiAssisted", await ScalarAsync<string>(database, Definition("CK_relocation_proposals_origin")));
        Assert.Equal(
            "r",
            await ScalarAsync<string>(
                database, "SELECT confdeltype::text FROM pg_constraint WHERE conname = 'FK_intelligence_ai_requests_warehouse'"));
        Assert.Contains(
            "created_at DESC, id DESC",
            await ScalarAsync<string>(database, "SELECT indexdef FROM pg_indexes WHERE indexname = 'IX_intelligence_ai_requests_warehouse'"));
        Assert.Contains(
            "member_id, created_at DESC",
            await ScalarAsync<string>(database, "SELECT indexdef FROM pg_indexes WHERE indexname = 'IX_intelligence_ai_requests_member'"));

        // Una propuesta AiAssisted sin explicación no entra.
        var rejected = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(
            database, "UPDATE wms.relocation_proposals SET origin = 'AiAssisted' WHERE id = @id", ("id", proposalId)));
        Assert.Equal("CK_relocation_proposals_ai", rejected.ConstraintName);
    }
}
