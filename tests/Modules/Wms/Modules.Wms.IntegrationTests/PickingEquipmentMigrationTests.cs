using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddPickingEquipment</c> (spec 2026-12-07 §4.1): aditiva. Su <c>Up</c> sólo crea las tres tablas, sus
/// <c>CHECK</c>, el índice de nombre sin mayúsculas y la FK a bodega; las bodegas y ubicaciones de antes quedan igual.</summary>
public sealed class PickingEquipmentMigrationTests
{
    private const string Constraints = """
        SELECT string_agg(conname, '|' ORDER BY conname) FROM pg_constraint
        WHERE conrelid = 'wms.equipment'::regclass AND contype IN ('c', 'f')
        """;

    // Host propio: migra la base.
    [Fact]
    public async Task TheUpOnlyAddsTablesAndKeepsEveryExistingRow()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Bodega, ubicaciones y dueño de antes de la migración.
        await ArrangeAsync(database, factory);

        const string Fingerprint = """
            SELECT (SELECT count(*) FROM wms.warehouses) || '|' || (SELECT count(*) FROM wms.locations) || '|' ||
                   (SELECT md5(string_agg(w::text, ',' ORDER BY w.id)) FROM wms.warehouses w) || '|' ||
                   (SELECT md5(string_agg(l::text, ',' ORDER BY l.id)) FROM wms.locations l)
            """;
        var before = await ScalarAsync<string>(database, Fingerprint);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WmsDbContext>();
            var migrator = context.GetService<IMigrator>();
            var migrations = context.Database.GetMigrations().ToList();
            var target = migrations.Single(m => m.EndsWith("_AddPickingEquipment", StringComparison.Ordinal));
            var previous = migrations[migrations.IndexOf(target) - 1];

            // El Down quita las tres tablas (sólo corre en un rollback manual); subir otra vez corre el Up real sobre los datos.
            await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);
            Assert.Null(await ScalarAsync<string>(database, "SELECT to_regclass('wms.equipment')::text"));
            await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        }

        Assert.Equal(before, await ScalarAsync<string>(database, Fingerprint));
        foreach (var table in new[] { "equipment_types", "equipment_type_seeds", "equipment" })
        {
            Assert.Equal(0L, await ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table}"));
        }

        Assert.Equal(
            "CK_equipment_base_position|CK_equipment_capacity|CK_equipment_compartments|CK_equipment_picking_modes|"
            + "CK_equipment_quantity|CK_equipment_restrictions|CK_equipment_size|CK_equipment_status|FK_equipment_type|FK_equipment_warehouse",
            await ScalarAsync<string>(database, Constraints));
        Assert.Equal(
            "r",
            await ScalarAsync<string>(
                database,
                "SELECT confdeltype::text FROM pg_constraint WHERE conname = 'FK_equipment_type' AND conrelid = 'wms.equipment'::regclass"));
        Assert.Equal(
            "r",
            await ScalarAsync<string>(
                database,
                "SELECT confdeltype::text FROM pg_constraint WHERE conname = 'FK_equipment_warehouse' AND conrelid = 'wms.equipment'::regclass"));

        // El nombre del tipo es único por tenant sin distinguir mayúsculas: el índice va por lower(name), escrito a mano.
        var tenant = Guid.Parse(TenantId);
        var insertType = "INSERT INTO wms.equipment_types (id, tenant_id, name, is_seed, version, created_at, updated_at) VALUES (@id, @t, @name, false, 1, now(), now())";
        await ExecuteAsync(database, insertType, ("id", Guid.CreateVersion7()), ("t", tenant), ("name", "Carro"));
        await Assert.ThrowsAnyAsync<Exception>(
            () => ExecuteAsync(database, insertType, ("id", Guid.CreateVersion7()), ("t", tenant), ("name", "CARRO")));
        Assert.Contains(
            "lower",
            await ScalarAsync<string>(database, "SELECT indexdef FROM pg_indexes WHERE indexname = 'IX_equipment_types_name'"));
        Assert.Equal(
            "true",
            await ScalarAsync<string>(
                database,
                "SELECT indisunique::text FROM pg_index WHERE indexrelid = 'wms.\"IX_equipment_warehouse_code\"'::regclass"));
    }
}
