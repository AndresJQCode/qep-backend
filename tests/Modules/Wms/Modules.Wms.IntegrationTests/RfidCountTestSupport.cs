using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Lo que comparten las pruebas del conteo por RFID (tarjeta 974).</summary>
internal static class RfidCountTestSupport
{
    /// <summary>Un conteo con una línea, por SQL: para lo que sólo necesita que la fila exista.</summary>
    public static async Task InsertCountAsync(TestDatabase database, Guid tenantId, Guid warehouseId, Guid rackId, Guid memberId)
    {
        var count = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_counts
                (id, tenant_id, warehouse_id, rack_id, counted_by, device_id, occurred_at, recorded_at, unknown_tags)
            VALUES (@id, @t, @w, @rack, @member, 'c72-01', now(), now(), 0)
            """,
            ("id", count),
            ("t", tenantId),
            ("w", warehouseId),
            ("rack", rackId),
            ("member", memberId));
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_count_lines (id, rfid_count_id, variant_id, tags_read, expected_qty, status)
            VALUES (@id, @count, @variant, 0, 0, 'Matches')
            """,
            ("id", Guid.CreateVersion7()),
            ("count", count),
            ("variant", Guid.CreateVersion7()));
    }
}
