using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Un <c>wmsStockMoved</c> para el tópico de una bodega. <see cref="FromLocationId"/> y <see cref="ToLocationId"/> son <c>null</c> cuando
/// esa ubicación es virtual (<c>PROVEEDOR</c>, <c>CLIENTE</c>, <c>AJUSTE</c>…): el visor no la dibuja y no tiene a dónde animar. En la base
/// nunca son nulos.
/// </summary>
internal sealed record StockMovedNotice(
    Guid TenantId,
    Guid WarehouseId,
    Guid MovementId,
    MovementReason Reason,
    Guid? FromLocationId,
    Guid? ToLocationId,
    string? HandlingUnitCode,
    DateTimeOffset OccurredAt);

/// <summary>Una bodega a la que el tope por commit le recortó avisos: <see cref="Total"/> es lo que habría salido sin el tope.</summary>
internal sealed record StockMovedCap(Guid TenantId, Guid WarehouseId, int Total);

internal sealed record StockMovedPlan(IReadOnlyList<StockMovedNotice> Notices, IReadOnlyList<StockMovedCap> Capped);

/// <summary>
/// Spec 2026-12-07 §2.1: decide qué avisos de <c>wmsStockMoved</c> salen de lo que el ledger anotó en un commit. Pura: no lee la base ni
/// publica; la unidad de trabajo publica el plan después del commit.
/// </summary>
internal static class WmsStockMovedPlanner
{
    public static StockMovedPlan Plan(IEnumerable<StagedStockMovement> staged, int maxPerWarehouse)
    {
        ArgumentNullException.ThrowIfNull(staged);

        // Una carga de saldos iniciales se omite por su motivo, no por su tamaño: no es un movimiento de piso que el visor deba animar
        // y cada fila iría de AJUSTE a un bin distinto, así que ni la fusión la agruparía.
        var fused = new Dictionary<NoticeKey, StockMovedNotice>();
        foreach (var movement in staged.Where(movement => movement.Reason != MovementReason.InitialLoad))
        {
            // Un lado virtual viaja nulo; con los dos virtuales no hay nada que animar.
            if (movement is { FromIsVirtual: true, ToIsVirtual: true })
            {
                continue;
            }

            Guid? from = movement.FromIsVirtual ? null : movement.FromLocationId;
            Guid? to = movement.ToIsVirtual ? null : movement.ToLocationId;

            // La placa de destino manda; el Putaway de placa deja el stock suelto en el bin y la placa que el visor anima es la de origen.
            var code = movement.ToHandlingUnitCode ?? movement.FromHandlingUnitCode;

            var warehouses = new List<Guid>(2);
            if (!movement.FromIsVirtual)
            {
                warehouses.Add(movement.FromWarehouseId);
            }

            if (!movement.ToIsVirtual && !warehouses.Contains(movement.ToWarehouseId))
            {
                warehouses.Add(movement.ToWarehouseId);
            }

            foreach (var warehouse in warehouses)
            {
                // Un aviso por ruta y por commit: la serie expande una entrada en un movimiento por unidad, y sin fundir una placa de 200
                // series serían 200 avisos idénticos. Queda el id y la hora del primero anotado.
                fused.TryAdd(
                    new NoticeKey(movement.TenantId, warehouse, movement.Reason, from, to, code),
                    new StockMovedNotice(
                        movement.TenantId, warehouse, movement.MovementId, movement.Reason, from, to, code, movement.OccurredAt));
            }
        }

        var notices = new List<StockMovedNotice>();
        var counts = new Dictionary<(Guid TenantId, Guid WarehouseId), int>();
        foreach (var notice in fused.Values)
        {
            var warehouse = (notice.TenantId, notice.WarehouseId);
            var total = counts.GetValueOrDefault(warehouse) + 1;
            counts[warehouse] = total;
            if (total <= maxPerWarehouse)
            {
                notices.Add(notice);
            }
        }

        var capped = counts
            .Where(pair => pair.Value > maxPerWarehouse)
            .Select(pair => new StockMovedCap(pair.Key.TenantId, pair.Key.WarehouseId, pair.Value))
            .ToList();
        return new StockMovedPlan(notices, capped);
    }

    private readonly record struct NoticeKey(
        Guid TenantId, Guid WarehouseId, MovementReason Reason, Guid? From, Guid? To, string? HandlingUnitCode);
}
