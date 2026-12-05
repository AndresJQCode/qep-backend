using BuildingBlocks.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma la ficha y el resumen del pedido de salida (BFF). Las lecturas van a la base: lo que la transacción acaba de crear tiene que
/// estar enviado (<see cref="IWmsUnitOfWork.FlushAsync"/>) antes de componer. Los totales y <c>quantityShort</c> salen del servidor.</summary>
public sealed class OutboundOrderComposer(
    IWarehouseRepository warehouses,
    IWmsCatalogReader catalog,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    IOutboundReservations reservations,
    IWmsMemberDirectory members,
    IWmsSettingsRepository settings,
    IHandlingUnitRepository handlingUnits,
    HandlingUnitDtoComposer handlingUnitComposer,
    IWarehouseTaskRepository tasks,
    IClock clock,
    ISerialUnitRepository serialUnits)
{
    public async Task<OutboundOrderDto> ComposeAsync(OutboundOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);

        var places = await PlacesAsync(order.TenantId, cancellationToken);
        var names = places.Names;
        var variantIds = order.Lines.Select(line => line.VariantId).Distinct().ToList();
        var variants = (await catalog.GetVariantsAsync(order.TenantId, variantIds, cancellationToken)).ToDictionary(variant => variant.VariantId);
        var stored = (await profiles.ListAsync(order.TenantId, variantIds, cancellationToken)).ToDictionary(profile => profile.VariantId);

        var located = await reservations.ListOpenLocatedForDisplayAsync(order.TenantId, [order.OrderId], cancellationToken);
        var codes = await warehouses.FindLocationCodesAsync(
            order.TenantId, [.. located.Select(reservation => new LocationId(reservation.LocationId!.Value)).Distinct()], cancellationToken);
        var lotRows = await lots.GetManyAsync(
            order.TenantId, [.. located.Where(reservation => reservation.LotId is not null).Select(reservation => reservation.LotId!.Value.Value).Distinct()], cancellationToken);

        var waiting = await reservations.ListAwaitingReplenishmentAsync(
            order.TenantId, [.. located.Select(reservation => reservation.Id)], cancellationToken);

        // Spec serie §7: las series despachadas, sólo si alguna línea es por serie (la consulta no corre en los demás pedidos).
        var shipped = stored.Values.Any(profile => profile.Tracking == TrackingPolicy.Serial)
            ? (await serialUnits.ListShippedAsync(order.TenantId, order.Id, cancellationToken))
                .Where(serial => serial.LineId is not null)
                .ToLookup(serial => serial.LineId!.Value, serial => serial.Serial)
            : Enumerable.Empty<string>().ToLookup(_ => Guid.Empty);

        var lines = order.Lines
            .OrderBy(line => line.Position)
            .Select(line =>
            {
                variants.TryGetValue(line.VariantId, out var variant);
                stored.TryGetValue(line.VariantId, out var profile);
                var allocations = located
                    .Where(reservation => reservation.DemandLineId == line.OrderLineId)
                    .OrderBy(reservation => codes.GetValueOrDefault(new LocationId(reservation.LocationId!.Value), string.Empty), StringComparer.Ordinal)
                    .ThenBy(reservation => reservation.Id)
                    .Select(reservation =>
                    {
                        var lot = reservation.LotId is { } lotId ? lotRows.GetValueOrDefault(lotId.Value) : null;
                        return new OutboundAllocationDto(
                            reservation.LocationId!.Value,
                            codes.GetValueOrDefault(new LocationId(reservation.LocationId!.Value), string.Empty),
                            reservation.LotId?.Value,
                            lot?.Code,
                            lot?.ExpirationDate,
                            reservation.Quantity,
                            KindOf(reservation, places, waiting));
                    })
                    .ToList();
                var inHand = InHandOf(order, line, located, places);
                return new OutboundOrderLineDto(
                    line.Id,
                    line.OrderLineId,
                    line.Position,
                    line.VariantId,
                    variant?.Code,
                    variant?.ProductName,
                    profile?.BaseUom.Value,
                    line.QuantityRequested,
                    line.QuantityAllocated,
                    line.QuantityAwaiting,
                    ShortOf(order, line),
                    line.LineStatus.ToString(),
                    allocations,
                    inHand + PickedOf(order, line),
                    inHand,
                    PickedOf(order, line),
                    PackedOf(order, line),
                    line.QuantityWaived,
                    [.. shipped[line.Id]]);
            })
            .ToList();
        var people = new[] { order.PackedBy, order.ShippedBy }.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var memberNames = people.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(order.TenantId, people, cancellationToken);
        var packedByName = order.PackedBy is { } packer ? memberNames.GetValueOrDefault(packer) : null;
        var shippedByName = order.ShippedBy is { } shipper ? memberNames.GetValueOrDefault(shipper) : null;
        var live = await LiveUnitsAsync(order, cancellationToken);
        var boxes = live.Count == 0 ? [] : await handlingUnitComposer.ComposeAsync(order.TenantId, live, order.OrderNumber, cancellationToken);

        var (requested, allocated, awaiting, missing) = Totals(order);
        var inHandTotal = order.Lines.Sum(line => InHandOf(order, line, located, places));
        var pickedTotal = order.Lines.Sum(line => PickedOf(order, line));
        // Despachado, las placas están cerradas: cuenta con cuántas salió. Es la única rama que paga una consulta más.
        var unitCount = order.Status == OutboundOrderStatus.Shipped
            ? (await reservations.CountDispatchedUnitsAsync(order.TenantId, [order.OrderId], cancellationToken)).GetValueOrDefault(order.OrderId)
            : live.Count;
        return new OutboundOrderDto(
            order.Id,
            order.OrderId,
            order.OrderNumber,
            order.Source,
            order.Status.ToString(),
            order.WarehouseId,
            names.GetValueOrDefault(order.WarehouseId, string.Empty),
            order.CustomerName,
            order.CarrierName,
            order.Lines.Count,
            requested,
            allocated,
            awaiting,
            missing,
            order.DueAt,
            order.ReleasedVia.ToString(),
            order.ReleasedAt,
            order.SourceChanged,
            order.Version,
            order.CancelReason,
            // T7 §6.3: AcceptShort depende del interruptor de la empresa; la pantalla no lo conoce.
            WmsActionNames.Of(order.ActionsWith(
                order.Status == OutboundOrderStatus.Short
                && (await settings.FindAsync(order.TenantId, cancellationToken))?.PartialDispatchEnabled == true)),
            lines,
            order.PackedAt,
            order.PackedBy,
            packedByName,
            order.ShippedAt,
            order.ShippedBy,
            shippedByName,
            order.TrackingNumber,
            order.Partial,
            boxes,
            SinceOf(order, await WaitingSinceAsync([order], places, cancellationToken)),
            inHandTotal + pickedTotal,
            inHandTotal,
            pickedTotal,
            order.Lines.Sum(line => PackedOf(order, line)),
            order.Lines.Sum(line => WaivedOf(order, line)),
            unitCount);
    }

    // T7 §6.3: las placas vivas del pedido (no Closed): las que están en una estación o en un carril.
    private async Task<IReadOnlyList<HandlingUnit>> LiveUnitsAsync(OutboundOrder order, CancellationToken cancellationToken) =>
        [
            .. (await handlingUnits.ListBySourceAsync(order.TenantId, HandlingUnitSources.OutboundOrder, order.Id, cancellationToken))
                .Where(unit => unit.Status != HandlingUnitStatus.Closed),
        ];

    public async Task<IReadOnlyList<OutboundOrderSummaryDto>> ComposeSummariesAsync(
        IReadOnlyList<OutboundOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
        {
            return [];
        }

        var places = await PlacesAsync(orders[0].TenantId, cancellationToken);
        var names = places.Names;
        var located = await reservations.ListOpenLocatedForDisplayAsync(
            orders[0].TenantId, [.. orders.Select(order => order.OrderId).Distinct()], cancellationToken);
        var unitCounts = await UnitCountsAsync(orders, cancellationToken);
        var waitingSince = await WaitingSinceAsync(orders, places, cancellationToken);
        return
        [
            .. orders.Select(order =>
            {
                var (requested, allocated, awaiting, missing) = Totals(order);
                var rows = located.Where(reservation => reservation.DemandId == order.OrderId).ToList();
                return new OutboundOrderSummaryDto(
                    order.Id,
                    order.OrderId,
                    order.OrderNumber,
                    order.Source,
                    order.Status.ToString(),
                    order.WarehouseId,
                    names.GetValueOrDefault(order.WarehouseId, string.Empty),
                    order.CustomerName,
                    order.CarrierName,
                    order.Lines.Count,
                    requested,
                    allocated,
                    awaiting,
                    missing,
                    order.DueAt,
                    order.ReleasedVia.ToString(),
                    order.ReleasedAt,
                    order.SourceChanged,
                    order.Version,
                    order.Lines.Sum(line => PickedOf(order, line)),
                    order.Lines.Sum(line => InHandOf(order, line, rows, places)),
                    order.Lines.Sum(line => PackedOf(order, line)),
                    order.PackedAt,
                    unitCounts.GetValueOrDefault(order.Id),
                    order.Partial,
                    order.ShippedAt,
                    SinceOf(order, waitingSince));
            }),
        ];
    }

    // Spec 2026-12-02 §4 y §6: la misma regla que la ficha (<c>LiveUnitsAsync</c>), sin una consulta por pedido: las placas no cerradas de los pedidos
    // que no salieron y las placas de las reservas consumidas de los despachados. Dos consultas como máximo por página, con el tenant.
    private async Task<IReadOnlyDictionary<Guid, int>> UnitCountsAsync(IReadOnlyList<OutboundOrder> orders, CancellationToken cancellationToken)
    {
        var tenantId = orders[0].TenantId;
        var counts = new Dictionary<Guid, int>();
        var shipped = orders.Where(order => order.Status == OutboundOrderStatus.Shipped).ToList();
        var live = orders.Where(order => order.Status != OutboundOrderStatus.Shipped).Select(order => order.Id).ToList();
        if (live.Count > 0)
        {
            foreach (var (id, count) in await handlingUnits.CountLiveBySourceAsync(tenantId, HandlingUnitSources.OutboundOrder, live, cancellationToken))
            {
                counts[id] = count;
            }
        }

        if (shipped.Count > 0)
        {
            var dispatched = await reservations.CountDispatchedUnitsAsync(tenantId, [.. shipped.Select(order => order.OrderId)], cancellationToken);
            foreach (var order in shipped)
            {
                counts[order.Id] = dispatched.GetValueOrDefault(order.OrderId);
            }
        }

        return counts;
    }

    // T8 §5.7: el mismo cálculo que el tablero. Sólo los pedidos que podrían esperar pagan la consulta.
    private async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> WaitingSinceAsync(
        IReadOnlyList<OutboundOrder> orders, Places places, CancellationToken cancellationToken)
    {
        var open = orders.Where(order => CrossDockWaiting.Statuses.Contains(order.Status)).ToList();
        if (open.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var now = clock.UtcNow;
        var crossedAt = await tasks.FindCrossDockedAtAsync(open[0].TenantId, [.. open.Select(order => order.Id)], cancellationToken);
        return open
            .Where(order => crossedAt.TryGetValue(order.Id, out var at)
                && at < CrossDockWaiting.Cutoff(now, places.MaxWaitHours.GetValueOrDefault(order.WarehouseId, Warehouse.DefaultCrossDockMaxWaitHours)))
            .ToDictionary(order => order.Id, order => crossedAt[order.Id]);
    }

    private static DateTimeOffset? SinceOf(OutboundOrder order, IReadOnlyDictionary<Guid, DateTimeOffset> waitingSince) =>
        waitingSince.TryGetValue(order.Id, out var since) ? since : null;

    /// <summary>Los nombres de las bodegas del tenant y su umbral de espera de lo cruzado y, para decir dónde está cada asignación, sus ubicaciones
    /// <c>HANDLING</c>, de empaque, de despacho y los muelles.</summary>
    private sealed record Places(
        Dictionary<Guid, string> Names,
        Dictionary<Guid, short> MaxWaitHours,
        HashSet<Guid> Handling,
        HashSet<Guid> Packing,
        HashSet<Guid> Shipping,
        HashSet<Guid> Receiving);

    private async Task<Places> PlacesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var all = await warehouses.ListAsync(tenantId, includeInactive: true, cancellationToken);
        return new Places(
            all.ToDictionary(warehouse => warehouse.Id.Value, warehouse => warehouse.Name),
            all.ToDictionary(warehouse => warehouse.Id.Value, warehouse => warehouse.CrossDockMaxWaitHours),
            [.. all.Where(warehouse => warehouse.HandlingLocationId is not null).Select(warehouse => warehouse.HandlingLocationId!.Value.Value)],
            [.. all.SelectMany(warehouse => warehouse.Locations).Where(location => location.Role == LocationRole.Packing).Select(location => location.Id.Value)],
            [.. all.SelectMany(warehouse => warehouse.Locations).Where(location => location.Role == LocationRole.Shipping).Select(location => location.Id.Value)],
            [.. all.SelectMany(warehouse => warehouse.Locations.Where(location => warehouse.IsReceiving(location.Id))).Select(location => location.Id.Value)]);
    }

    private static string KindOf(Reservation reservation, Places places, IReadOnlySet<Guid> waiting) =>
        places.Handling.Contains(reservation.LocationId!.Value) ? "InHand"
        : places.Packing.Contains(reservation.LocationId!.Value) && reservation.HandlingUnitId is not null ? "Packed"
        // T7 §6.3: una fila dentro de una placa en un carril de despacho.
        : places.Shipping.Contains(reservation.LocationId!.Value) && reservation.HandlingUnitId is not null ? "Staged"
        : places.Packing.Contains(reservation.LocationId!.Value) ? "Picked"
        : waiting.Contains(reservation.Id) ? "Reserve"
        // T8 §6.3: en el muelle, esperando su CrossDock.
        : places.Receiving.Contains(reservation.LocationId!.Value) ? "CrossDock"
        : "Pickable";

    // T6 §5.7: lo de la mano son las filas abiertas del pedido en HANDLING (un solo Pick abierto por pedido). Un pedido cancelado ya las soltó: las filas
    // abiertas con sus mismos ids son las del pedido que lo reemplazó (comparten OrderId y OrderLineId), así que lo cancelado vale 0 (spec 2026-12-02 §5).
    private static decimal InHandOf(OutboundOrder order, OutboundOrderLine line, IReadOnlyList<Reservation> located, Places places) =>
        IsVoid(order, line) ? 0m : located
            .Where(reservation => reservation.DemandId == order.OrderId
                && reservation.DemandLineId == line.OrderLineId
                && places.Handling.Contains(reservation.LocationId!.Value))
            .Sum(reservation => reservation.Quantity);

    // Spec 2026-12-02 §5: una línea cancelada, o cualquier línea de un pedido cancelado, no aporta nada. Las cantidades salen de estas funciones para
    // que ficha, línea y lista no diverjan. Excepción: QuantityWaived de la línea viaja crudo (D-3 no lo nombra); WaivedOf sólo alimenta el total.
    private static bool IsVoid(OutboundOrder order, OutboundOrderLine line) =>
        order.Status == OutboundOrderStatus.Cancelled || line.LineStatus == OutboundLineStatus.Cancelled;

    private static decimal PickedOf(OutboundOrder order, OutboundOrderLine line) => IsVoid(order, line) ? 0m : line.QuantityPicked;

    private static decimal PackedOf(OutboundOrder order, OutboundOrderLine line) => IsVoid(order, line) ? 0m : line.QuantityPacked;

    private static decimal WaivedOf(OutboundOrder order, OutboundOrderLine line) => IsVoid(order, line) ? 0m : line.QuantityWaived;

    // Una línea cancelada no pide nada: no falta nada de ella.
    private static decimal ShortOf(OutboundOrder order, OutboundOrderLine line) => IsVoid(order, line) ? 0m : line.QuantityShort;

    private static (decimal Requested, decimal Allocated, decimal Awaiting, decimal Short) Totals(OutboundOrder order)
    {
        var active = order.Lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled && order.Status != OutboundOrderStatus.Cancelled).ToList();
        return (
            active.Sum(line => line.QuantityRequested),
            active.Sum(line => line.QuantityAllocated),
            active.Sum(line => line.QuantityAwaiting),
            active.Sum(line => line.QuantityShort));
    }
}
