using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Una clave del contenido de una placa sembrada: variante, lote, estado y cantidad.</summary>
internal sealed record PlacaContent(Guid VariantId, decimal Quantity, StockStatus Status = StockStatus.Received, Guid? LotId = null);

/// <summary>Cómo arman las pruebas de T4b una placa en el muelle (sembrada por SQL, <c>Active</c>, y su contenido traído del proveedor por el
/// ledger, como lo deja la recepción) y su tarea <c>Putaway</c> de placa.</summary>
internal static class HandlingUnitPutawayTestSupport
{
    /// <summary>Una placa <c>Active</c> en el muelle con <paramref name="contents"/> adentro.</summary>
    public static async Task<Guid> SeedPlacaAtDockAsync(
        PostgreSqlContainer database, QepApiFactory factory, LedgerSetup s, params PlacaContent[] contents)
    {
        var unit = await SeedHandlingUnitAsync(database, s, s.Receiving);
        await PostAsync(
            factory,
            Batch(
                s,
                [.. contents.Select(content => new LedgerEntry(
                    new StockKey(s.OwnerId, s.Supplier, content.VariantId, content.LotId, content.Status),
                    new StockKey(s.OwnerId, s.Receiving, content.VariantId, content.LotId, content.Status, unit),
                    content.Quantity,
                    null,
                    MovementReason.Receipt,
                    null,
                    DateTimeOffset.UtcNow))]));
        return unit;
    }

    /// <summary>La tarea <c>Putaway</c> de la placa, publicada y sin destino, como la genera el sistema.</summary>
    public static async Task<WarehouseTask> SeedPlacaPutawayAsync(QepApiFactory factory, LedgerSetup s, Guid unit)
    {
        var task = WarehouseTask.CreatePutaway(
            s.TenantId,
            $"T-{Guid.NewGuid():N}"[..32],
            new WarehouseId(s.WarehouseId),
            new OwnerId(s.OwnerId),
            [WarehouseTaskLine.CreateHandlingUnitPutaway(unit, new LocationId(s.Receiving))],
            TaskSourceType.Receipt,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        await SaveAsync(factory, task);
        return task;
    }

    public static Task<string> PlacaStatusAsync(PostgreSqlContainer database, Guid unit) =>
        ScalarAsync<string>(database, "SELECT status FROM wms.handling_units WHERE id = @id", ("id", unit));

    public static Task<Guid> PlacaLocationAsync(PostgreSqlContainer database, Guid unit) =>
        ScalarAsync<Guid>(database, "SELECT current_location_id FROM wms.handling_units WHERE id = @id", ("id", unit));

    /// <summary>Lo que queda dentro de la placa, en cualquier ubicación y estado.</summary>
    public static Task<decimal> InsidePlacaAsync(PostgreSqlContainer database, Guid unit) =>
        ScalarAsync<decimal>(
            database, "SELECT coalesce(sum(on_hand), 0) FROM wms.stock_balances WHERE handling_unit_id = @id", ("id", unit));

    /// <summary>El saldo suelto (sin placa) de una clave.</summary>
    public static Task<decimal> LooseAsync(
        PostgreSqlContainer database, LedgerSetup s, Guid location, Guid variant, StockStatus status, Guid? lot = null) =>
        OnHandAsync(database, new StockKey(s.OwnerId, location, variant, lot, status));

    public static Task<long> TaskMovementsAsync(PostgreSqlContainer database) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.stock_movements WHERE document_type = 'Task'");
}
