using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence.Migrations;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddPickingLocations</c> (spec T6 §5.2, §8; plan V-12, V-15): la ubicación <c>HANDLING</c> por bodega, su
/// backfill idempotente y la que nace con una bodega nueva.</summary>
public sealed class PickingLocationsMigrationTests
{
    private static Task<long> HandlingCountAsync(PostgreSqlContainer database, Guid warehouseId) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.locations WHERE warehouse_id = @w AND role = 'Handling'", ("w", warehouseId));

    [Fact]
    public async Task HandlingBackfillCreatesOneLocationPerWarehouseAndIsIdempotent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var bog = await CreateWarehouseAsync(manager, "BOG");
        var med = await CreateWarehouseAsync(manager, "MED");

        // Las dos bodegas quedan como antes de la migración: sin HANDLING ni su id. BOG queda inactiva (el backfill también la
        // cubre: una bodega que se reactiva tiene que poder recoger); en MED el usuario ya tiene un bin llamado HANDLING. Las
        // bodegas nuevas nacen con LocationCodes.Handling (EN-MANO), así que el escenario le pone el código que esa migración vio.
        await ExecuteAsync(
            database,
            """
            UPDATE wms.warehouses SET handling_location_id = NULL WHERE id IN (@bog, @med);
            UPDATE wms.warehouses SET is_active = false WHERE id = @bog;
            DELETE FROM wms.locations WHERE warehouse_id = @bog AND role = 'Handling';
            UPDATE wms.locations SET role = 'Storage', allows_storage = true, allows_picking = true, code = 'HANDLING', path = 'MED/HANDLING'
             WHERE warehouse_id = @med AND role = 'Handling';
            """,
            ("bog", bog.Id),
            ("med", med.Id));
        var versionBefore = await ScalarAsync<long>(database, "SELECT version FROM wms.warehouses WHERE id = @w", ("w", med.Id));

        await ExecuteAsync(database, AddPickingLocations.HandlingBackfillSql);
        await ExecuteAsync(database, AddPickingLocations.HandlingBackfillSql);

        foreach (var (warehouse, code) in new[] { (bog, "HANDLING"), (med, "HANDLING-1") })
        {
            Assert.Equal(1L, await HandlingCountAsync(database, warehouse.Id));
            var row = await ScalarAsync<string>(
                database,
                """
                SELECT concat_ws('|', l.code, l.path, l.kind, l.is_virtual::text, l.allows_storage::text, l.allows_picking::text, l.status,
                                 coalesce(l.max_units::text, 'null'), l.putaway_priority, cardinality(l.storage_classes), l.version,
                                 (l.parent_id IS NULL)::text, (l.tenant_id = w.tenant_id)::text, (w.handling_location_id = l.id)::text)
                  FROM wms.locations l JOIN wms.warehouses w ON w.id = l.warehouse_id
                 WHERE l.warehouse_id = @w AND l.role = 'Handling'
                """,
                ("w", warehouse.Id));
            Assert.Equal($"{code}|{warehouse.Code}/{code}|Bin|false|false|false|Active|null|0|0|1|true|true|true", row);
        }

        // El backfill no toca la versión de la bodega (precedente AddInboundReceiving).
        Assert.Equal(versionBefore, await ScalarAsync<long>(database, "SELECT version FROM wms.warehouses WHERE id = @w", ("w", med.Id)));
    }

    [Fact]
    public async Task ANewWarehouseIsSavedWithItsHandlingLocation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var warehouse = await CreateWarehouseAsync(CreateManager(factory), "BOG");

        Assert.Equal(1L, await HandlingCountAsync(database, warehouse.Id));
        Assert.Equal(
            $"{LocationCodes.Handling}|BOG/{LocationCodes.Handling}|false|false|false|true",
            await ScalarAsync<string>(
                database,
                """
                SELECT concat_ws('|', l.code, l.path, l.is_virtual::text, l.allows_storage::text, l.allows_picking::text, (w.handling_location_id = l.id)::text)
                  FROM wms.locations l JOIN wms.warehouses w ON w.id = l.warehouse_id
                 WHERE l.warehouse_id = @w AND l.role = 'Handling'
                """,
                ("w", warehouse.Id)));
    }
}
