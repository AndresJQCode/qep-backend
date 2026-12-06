using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddHandlingUnitsAndPacking</c> (spec T7 §5.3 y §8, plan V-11): la tabla de placas, sus restricciones y las FK
/// desde saldos y reservas, más los valores nuevos de empaque en los <c>CHECK</c>.</summary>
public sealed class HandlingUnitMigrationTests
{
    [Fact]
    public async Task HandlingUnitsTableHasItsChecksAndIndexes()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var constraints = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(conname, ',' ORDER BY conname) FROM pg_constraint
             WHERE conrelid = 'wms.handling_units'::regclass AND contype IN ('c', 'f', 'p')
            """);
        Assert.Equal(
            "CK_handling_units_closed,CK_handling_units_kind,CK_handling_units_status,FK_handling_units_location,FK_handling_units_owner,"
            + "FK_handling_units_warehouse,PK_handling_units",
            constraints);
        var indexes = await ScalarAsync<string>(
            database,
            "SELECT string_agg(indexname, ',' ORDER BY indexname) FROM pg_indexes WHERE schemaname = 'wms' AND tablename = 'handling_units'");
        Assert.Equal("IX_handling_units_location,IX_handling_units_source,IX_handling_units_tenant_code,PK_handling_units", indexes);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM pg_indexes WHERE indexname = 'IX_tasks_open_pack'"));
    }

    [Fact]
    public async Task BalancesAndReservationsReferenceTheUnit()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        // La línea del Stage apunta a su placa desde AddStagingAndDispatch (T7b, plan V-11); la novedad y el conteo de recepción desde
        // AddReceivingHandlingUnits (T3b) y la serie desde AddSerialTracking.
        Assert.Equal(
            "FK_incidents_handling_unit,FK_receipt_counts_handling_unit,FK_reservations_handling_unit,FK_serial_units_handling_unit,"
            + "FK_stock_balances_handling_unit,FK_task_lines_handling_unit",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(conname, ',' ORDER BY conname) FROM pg_constraint
                 WHERE confrelid = 'wms.handling_units'::regclass AND contype = 'f'
                """));
        var checks = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(pg_get_constraintdef(oid), ' | ' ORDER BY conname) FROM pg_constraint
             WHERE conname IN ('CK_tasks_type', 'CK_outbound_orders_status', 'CK_incidents_type', 'CK_task_assignment_modes_type')
            """);
        Assert.Contains("'Pack'", checks, StringComparison.Ordinal);
        Assert.Contains("'Packed'", checks, StringComparison.Ordinal);
        Assert.Contains("'PackShort'", checks, StringComparison.Ordinal);
        Assert.Contains("'OrderChanged'", checks, StringComparison.Ordinal);
    }
}
