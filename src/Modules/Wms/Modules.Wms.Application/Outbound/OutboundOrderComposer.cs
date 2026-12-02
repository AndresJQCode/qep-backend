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
    IClock clock)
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
                    line.QuantityPacked,
                    line.QuantityWaived);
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
            SinceOf(order, await WaitingSinceAsync([order], places, cancellationToken)));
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
        var unitCounts = new Dictionary<Guid, int>();
        foreach (var order in orders.Where(order => order.PackedAt is not null))
        {
            unitCounts[order.Id] = (await LiveUnitsAsync(order, cancellationToken)).Count;
        }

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
                    order.Lines.Sum(line => line.QuantityPacked),
                    order.PackedAt,
                    unitCounts.GetValueOrDefault(order.Id),
                    order.Partial,
                    order.ShippedAt,
                    SinceOf(order, waitingSince));
            }),
        ];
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

    // T6 §5.7: lo de la mano son las filas abiertas del pedido en HANDLING (un solo Pick abierto por pedido). Un pedido cancelado ya las soltó.
    private static decimal InHandOf(OutboundOrder order, OutboundOrderLine line, IReadOnlyList<Reservation> located, Places places) =>
        located
            .Where(reservation => reservation.DemandId == order.OrderId
                && reservation.DemandLineId == line.OrderLineId
                && places.Handling.Contains(reservation.LocationId!.Value))
            .Sum(reservation => reservation.Quantity);

    private static decimal PickedOf(OutboundOrder order, OutboundOrderLine line) =>
        order.Status == OutboundOrderStatus.Cancelled || line.LineStatus == OutboundLineStatus.Cancelled ? 0m : line.QuantityPicked;

    // Una línea cancelada no pide nada: no falta nada de ella.
    private static decimal ShortOf(OutboundOrder order, OutboundOrderLine line) =>
        order.Status == OutboundOrderStatus.Cancelled || line.LineStatus == OutboundLineStatus.Cancelled ? 0m : line.QuantityShort;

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
