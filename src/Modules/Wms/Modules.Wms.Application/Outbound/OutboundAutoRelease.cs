using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// La liberación automática por regla (spec T5 §5.1, §6.2, D-4). Corre dentro del aplicador del inventario básico, justo después de reservar y en
/// la <b>misma transacción</b>: la fila ya está <c>Reserved</c>, el candado <c>inventory-document:Order:{id}</c> ya está tomado y el orden por
/// documento está garantizado, así que no hay worker nuevo. Hace lo mismo que liberar a mano (<see cref="ReleaseOutboundOrderHandler"/>) con tres
/// diferencias: el actor es el sistema (<c>Guid.Empty</c>), no compara versiones (el evento <b>es</b> la versión) y no lleva recibo de
/// idempotencia ni <c>dueAt</c> (D-14).
/// <para>Las líneas del pedido de salida salen del <b>evento</b> y no de una lectura nueva de Quotations: la foto que se aparta tiene que ser la
/// misma que acaba de reservar el inventario básico. Quotations sólo aporta el nombre del cliente y de la transportadora, que el evento no trae;
/// si ya no encuentra el pedido, no se libera.</para>
/// <para><b>Nada de lo que depende del pedido o de la regla lanza</b>: un mensaje que falla se reintenta entero, reserva incluida, y una regla mal
/// puesta atascaría la reserva del inventario básico (anti-meta de §2). Un pedido sin líneas físicas, sin bodega que lo reciba o que ya cambió de estado
/// en Quotations queda <c>Reserved</c>; una asignación en disputa deja el pedido de salida <c>Pending</c>. En los dos casos queda un aviso en el log y el
/// supervisor lo resuelve a mano. La excepción es un pedido que ya no existe en Quotations (tarjeta 719): queda <c>Reserved</c> y lo suelta el
/// <c>deleted</c>, que llega detrás, no el supervisor.</para>
/// </summary>
public sealed class OutboundAutoRelease(
    IOutboundRuleRepository rules,
    IWarehouseRepository warehouses,
    IOwnerRepository owners,
    IWmsOrderReader orders,
    IOutboundOrderRepository outboundOrders,
    OutboundAllocator allocator,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IInventoryEventTelemetry telemetry,
    IClock clock) : IOutboundAutoRelease
{
    private const int NameMaxLength = 200;
    private static readonly LedgerActor SystemActor = new(Guid.Empty, LedgerActorType.System, null);

    public async Task<bool> TryReleaseAsync(ParsedInventoryEvent evt, DocumentStockState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(state);

        // Sin fuente conocida no hay regla que mirar (un payload viejo sin el campo): el pedido sigue el camino manual.
        if (!OutboundSources.TryParse(evt.Source, out var source))
        {
            return false;
        }

        var rule = await rules.FindAsync(evt.TenantId, source, cancellationToken);
        if (rule is not { ReleaseMode: OutboundReleaseMode.Auto })
        {
            return false;
        }

        var lines = evt.Lines
            .Where(line => line.VariantId is not null && line.Kind == ProductKind.Physical)
            .Select(line => new OutboundLineSnapshot(line.LineId, line.VariantId, line.Quantity, true))
            .ToList();
        if (lines.Count == 0)
        {
            Skip(evt, source, "no physical lines");
            return false;
        }

        // La bodega de la regla, o la principal de este momento (la que acaba de resolver la reserva).
        var warehouseId = rule.ResolveWarehouse(state.WarehouseId);
        var warehouse = warehouseId is { } id
            ? await warehouses.GetAsync(evt.TenantId, new WarehouseId(id), cancellationToken)
            : null;
        if (warehouse is not { IsActive: true })
        {
            Skip(evt, source, "the rule has no active warehouse");
            return false;
        }

        // El evento se escribe en la transacción que crea el pedido: si no se encuentra, el pedido se eliminó (o es de otro tenant). Queda
        // Reserved y el deleted, que llega detrás, libera la reserva (tarjeta 719).
        var order = await orders.GetAsync(evt.TenantId, evt.DocumentId, cancellationToken);
        if (order is null)
        {
            Skip(evt, source, "the order no longer exists in Quotations");
            return false;
        }

        // Quotations puede ir por delante del evento: si el pedido ya no está abierto y sin preparar, el evento que lo cambió va a llegar
        // detrás de éste, y liberar ahora apartaría lo de un pedido que la consola ya movió.
        if (order is not { Status: WmsOrderStatus.Open, Fulfillment: WmsOrderFulfillment.NotPrepared })
        {
            Skip(evt, source, $"the order is {order.Status}/{order.Fulfillment} in Quotations");
            return false;
        }

        var now = clock.UtcNow;
        var owner = await owners.GetSelfAsync(evt.TenantId, cancellationToken);
        var outbound = OutboundOrder.Release(
            evt.TenantId,
            warehouse.Id.Value,
            owner.Id.Value,
            evt.DocumentId,
            evt.OrderNumber ?? order.Number,
            Truncate(order.CustomerName),
            Truncate(order.CarrierName),
            source,
            evt.Version,
            null,
            OutboundReleaseVia.Rule,
            Guid.Empty,
            lines,
            now);
        state.HandToOutbound(now);
        outboundOrders.Add(outbound);

        var contended = false;
        // Spec T6 D-14: sin estación de empaque activa no hay dónde entregar lo recogido. El pedido se libera y queda Pending, con su aviso,
        // como una asignación en disputa: el supervisor crea la estación y pulsa «Asignar».
        var withoutPacking = rule.AllocationMode == OutboundAllocationMode.Rules && !OutboundPackingStations.HasActive(warehouse);
        if (withoutPacking)
        {
            Skip(evt, source, "the warehouse has no active packing station; the outbound order stays pending");
        }
        else if (rule.AllocationMode == OutboundAllocationMode.Rules)
        {
            // La demanda recién abierta tiene que estar en la base: la asignación la reduce con una consulta.
            await unitOfWork.FlushAsync(cancellationToken);
            try
            {
                await allocator.AllocateAsync(outbound, SystemActor, cancellationToken);
            }
            catch (ResourceConflictException exception) when (exception.Code == WmsErrorCodes.OutboundAllocationContended)
            {
                // El stock se movió tres veces mientras se planeaba: el pedido de salida queda Pending (la estrategia no tocó ni un saldo) y el
                // supervisor pulsa «Asignar». Lo que nunca puede pasar es que esto frene la reserva del inventario básico.
                contended = true;
                Skip(evt, source, "the allocation was contended; the outbound order stays pending");
            }
        }

        auditRecorder.Record(
            evt.TenantId,
            Guid.Empty,
            WmsActorType.System,
            OutboundReleased,
            Resources.OutboundOrder,
            outbound.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["orderId"] = outbound.OrderId.ToString(),
                ["orderNumber"] = outbound.OrderNumber,
                ["source"] = outbound.Source,
                ["warehouseId"] = outbound.WarehouseId.ToString(),
                ["releasedVia"] = outbound.ReleasedVia.ToString(),
                ["status"] = outbound.Status.ToString(),
                ["allocationContended"] = contended ? "true" : null,
            },
            now);
        return true;
    }

    private void Skip(ParsedInventoryEvent evt, string source, string reason) =>
        telemetry.AutoReleaseSkipped(evt.TenantId, evt.DocumentId, source, reason);

    private static string? Truncate(string? value) =>
        value is { Length: > NameMaxLength } ? value[..NameMaxLength] : value;
}
