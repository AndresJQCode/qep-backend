using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddStagingAndDispatch</c> (spec T7 §5.7-§5.9 y §8, plan V-11): la línea de tarea sin variante con su placa, el tipo
/// <c>Stage</c>, los estados <c>Staged</c> y <c>Shipped</c>, lo renunciado de una línea y el interruptor del despacho parcial.</summary>
public sealed class StagingMigrationTests
{
    [Fact]
    public async Task StageLinesNeedAVariantOrAUnit()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var subject = await ScalarAsync<string>(
            database, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'CK_task_lines_subject'");
        Assert.Contains("variant_id IS NOT NULL", subject, StringComparison.Ordinal);
        Assert.Contains("handling_unit_id IS NOT NULL", subject, StringComparison.Ordinal);
        Assert.Equal(
            "YES",
            await ScalarAsync<string>(
                database,
                "SELECT is_nullable FROM information_schema.columns WHERE table_schema = 'wms' AND table_name = 'task_lines' AND column_name = 'variant_id'"));
        Assert.Equal(
            "FK_task_lines_handling_unit",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(conname, ',' ORDER BY conname) FROM pg_constraint
                 WHERE conrelid = 'wms.task_lines'::regclass AND confrelid = 'wms.handling_units'::regclass AND contype = 'f'
                """));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM pg_indexes WHERE indexname = 'IX_tasks_open_stage'"));
    }

    [Fact]
    public async Task TheStatusChecksTakeStagedAndShipped()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var checks = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(pg_get_constraintdef(oid), ' | ' ORDER BY conname) FROM pg_constraint
             WHERE conname IN ('CK_tasks_type', 'CK_outbound_orders_status', 'CK_task_assignment_modes_type')
            """);
        Assert.Equal(2, checks.Split("'Stage'").Length - 1);
        Assert.Contains("'Staged'", checks, StringComparison.Ordinal);
        Assert.Contains("'Shipped'", checks, StringComparison.Ordinal);
        Assert.Equal(
            "outbound_order_lines.quantity_waived,outbound_orders.partial,outbound_orders.shipped_at,outbound_orders.shipped_by,"
            + "outbound_orders.tracking_number,settings.partial_dispatch_enabled",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(table_name || '.' || column_name, ',' ORDER BY table_name, column_name) FROM information_schema.columns
                 WHERE table_schema = 'wms'
                   AND (table_name, column_name) IN (('outbound_order_lines', 'quantity_waived'), ('outbound_orders', 'partial'),
                        ('outbound_orders', 'shipped_at'), ('outbound_orders', 'shipped_by'), ('outbound_orders', 'tracking_number'),
                        ('settings', 'partial_dispatch_enabled'))
                """));
    }
}
