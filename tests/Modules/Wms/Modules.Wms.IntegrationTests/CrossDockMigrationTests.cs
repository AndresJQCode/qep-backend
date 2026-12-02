using Modules.Wms.Domain.Tasks;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddCrossDock</c> (spec T8 §8): el interruptor y el umbral por bodega, apagado y con 24 h por defecto (también para
/// la fila que inserta un pod viejo sin conocer las columnas), y el tipo de tarea <c>CrossDock</c> en los dos <c>CHECK</c> de tipos.</summary>
public sealed class CrossDockMigrationTests
{
    [Fact]
    public async Task CrossDockMigrationAddsTheSwitchAndTheType()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.Equal(
            "cross_dock_enabled:boolean:NO:false|cross_dock_max_wait_hours:smallint:NO:24",
            await ScalarAsync<string>(
                database,
                """
                SELECT string_agg(column_name || ':' || data_type || ':' || is_nullable || ':' || column_default, '|' ORDER BY column_name)
                FROM information_schema.columns
                WHERE table_schema = 'wms' AND table_name = 'warehouses' AND column_name LIKE 'cross_dock%'
                """));
        Assert.Equal(
            "CHECK (((cross_dock_max_wait_hours >= 1) AND (cross_dock_max_wait_hours <= 168)))",
            await ScalarAsync<string>(
                database, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'CK_warehouses_cross_dock_max_wait_hours'"));
        var checks = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(pg_get_constraintdef(oid), ' | ' ORDER BY conname) FROM pg_constraint
             WHERE conname IN ('CK_tasks_type', 'CK_task_assignment_modes_type')
            """);
        Assert.Equal(2, checks.Split($"'{nameof(WarehouseTaskType.CrossDock)}'").Length - 1);
    }
}
