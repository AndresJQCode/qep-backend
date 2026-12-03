using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Revisión final T7 G2 y B3: el supervisor cancela una <c>Exchange</c> de un pedido de salida o una de sus líneas. Sin esto, la línea «traer» cancelada
/// dejaba la asignación de A abierta en el bin del pick para siempre (nadie la trae y el despacho no la consume), y la línea «devolver B» cancelada dejaba
/// a B libre en la estación sin dueño.
/// <list type="bullet">
/// <item>Lo que la línea «traer» no trajo se suelta como su faltante (<see cref="ExchangeRules.ReleaseUnbroughtAsync"/>) y el alocador lo re-asigna en
/// la única llamada al ledger, con lo soltado en el mismo lote (como el <c>short</c> de esa línea: no vuelve a pedirlo al mismo bin). La re-asignación
/// se audita como la asignación a mano. Con el pedido cancelado no hace nada: su cancelación ya soltó todo.</item>
/// <item>Lo que la línea «devolver B» no devolvió vuelve por un <c>Putaway</c> de devolución desde la estación (<see cref="OutboundReturns"/>), también
/// con el pedido cancelado.</item>
/// </list>
/// Corre por <c>afterMutate</c> de <see cref="SupervisorTaskRunner"/>, bajo el candado del documento y con la tarea bloqueada. Orden: <c>task-seq</c>
/// → saldos.
/// </summary>
public sealed class ExchangeCancellationReleaser(
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IWarehouseTaskRepository tasks,
    OutboundReturns returns,
    OutboundAllocator allocator,
    OutboundPackPlanner packPlanner,
    IExecutionContext executionContext,
    IWmsAuditRecorder auditRecorder)
{
    public async Task ReleaseAsync(
        WarehouseTask task, IReadOnlyCollection<Guid> cancelledLineIds, Guid actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(cancelledLineIds);
        if (task.Type != WarehouseTaskType.Exchange
            || task.SourceType != TaskSourceType.OutboundOrder
            || task.SourceId is not { } outboundOrderId
            || cancelledLineIds.Count == 0)
        {
            return;
        }

        var order = await outboundOrders.GetAsync(task.TenantId, outboundOrderId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var lines = task.Lines
            .Where(line => cancelledLineIds.Contains(line.Id) && line.Status == TaskLineStatus.Cancelled && line.Remaining > 0m)
            .ToList();
        var giveBack = lines.Where(line => line.ReservationId is null).ToList();
        List<WarehouseTaskLine> bring = order.Status == OutboundOrderStatus.Cancelled ? [] : lines.Where(line => line.ReservationId is not null).ToList();
        if (giveBack.Count == 0 && bring.Count == 0)
        {
            return;
        }

        await tasks.LockNumberingAsync(task.TenantId, cancellationToken);
        await returns.CreateAsync(
            order,
            [.. giveBack.Select(line => new ReturnStock(line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value, null, line.Remaining))],
            now,
            cancellationToken);
        if (bring.Count == 0)
        {
            return;
        }

        var releases = new Dictionary<StockKey, decimal>();
        foreach (var line in bring)
        {
            foreach (var (key, quantity) in await ExchangeRules.ReleaseUnbroughtAsync(reservations, demandReservations, order, line, cancellationToken))
            {
                releases[key] = releases.GetValueOrDefault(key) + quantity;
            }
        }

        var allocated = await allocator.AllocateAsync(order, new LedgerActor(actor, LedgerActorType.Human, null), cancellationToken, releases);
        await packPlanner.SyncAsync(order, now, cancellationToken);
        await demandReservations.EnqueueChangesAsync(cancellationToken);
        if (allocated > 0m)
        {
            auditRecorder.Record(
                task.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                WmsAuditActions.OutboundAllocated,
                WmsAuditActions.Resources.OutboundOrder,
                order.Id.ToString(),
                new Dictionary<string, string?>
                {
                    ["orderNumber"] = order.OrderNumber,
                    ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["status"] = order.Status.ToString(),
                },
                now);
        }
    }
}
