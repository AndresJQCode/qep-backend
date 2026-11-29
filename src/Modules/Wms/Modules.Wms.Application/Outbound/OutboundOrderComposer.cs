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
    IOutboundReservations reservations)
{
    public async Task<OutboundOrderDto> ComposeAsync(OutboundOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);

        var names = await WarehouseNamesAsync(order.TenantId, cancellationToken);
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
                            waiting.Contains(reservation.Id) ? "Reserve" : "Pickable");
                    })
                    .ToList();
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
                    allocations);
            })
            .ToList();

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
            WmsActionNames.Of(order.AllowedActions),
            lines);
    }

    public async Task<IReadOnlyList<OutboundOrderSummaryDto>> ComposeSummariesAsync(
        IReadOnlyList<OutboundOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
        {
            return [];
        }

        var names = await WarehouseNamesAsync(orders[0].TenantId, cancellationToken);
        return
        [
            .. orders.Select(order =>
            {
                var (requested, allocated, awaiting, missing) = Totals(order);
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
                    order.Version);
            }),
        ];
    }

    private async Task<Dictionary<Guid, string>> WarehouseNamesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await warehouses.ListAsync(tenantId, includeInactive: true, cancellationToken))
            .ToDictionary(warehouse => warehouse.Id.Value, warehouse => warehouse.Name);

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
