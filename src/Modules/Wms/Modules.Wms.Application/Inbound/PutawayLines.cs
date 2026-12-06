using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Lo que una tarea de almacenamiento dirigido tiene que llevar: una variante, su lote (si lo tiene) y cuánto.</summary>
public sealed record PutawayLine(Guid VariantId, LotId? Lot, decimal Quantity);

/// <summary>Quién originó las tareas de almacenamiento dirigido: la recepción que se confirmó o la novedad que se resolvió.</summary>
public sealed record PutawaySource(Modules.Wms.Domain.Tasks.TaskSourceType Type, Guid Id);

/// <summary>De qué partes de un reparto sale una tarea <c>Putaway</c> (spec T4 §5.2). Sólo lo <c>Received</c>: lo que va a cuarentena o
/// a dañado espera la decisión del supervisor y <c>LotMissing</c> no entró al stock. Una línea por cada <c>(variante, lote)</c>, con las
/// cantidades sumadas, en el orden en que aparecen. Lo recibido dentro de una placa espera en el muelle (T3b D-4): T4 mueve sólo suelto.</summary>
public static class PutawayLines
{
    public static IReadOnlyList<PutawayLine> FromAllocations(
        IReadOnlyList<ReceiptAllocation> allocations, Func<ReceiptAllocation, LotId?> lotOf)
    {
        ArgumentNullException.ThrowIfNull(allocations);
        ArgumentNullException.ThrowIfNull(lotOf);

        return
        [
            .. allocations
                .Where(allocation => allocation.Kind == ReceiptAllocationKind.Received
                    && allocation.Quantity > 0
                    && allocation.HandlingUnitId is null)
                .Select(allocation => (allocation.VariantId, Lot: lotOf(allocation), allocation.Quantity))
                .GroupBy(part => (part.VariantId, part.Lot))
                .Select(group => new PutawayLine(group.Key.VariantId, group.Key.Lot, group.Sum(part => part.Quantity))),
        ];
    }
}
