using BuildingBlocks.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.Application;

/// <summary>
/// La asignación del pedido de salida (spec T5 §5.4): <b>plan, bloqueo en orden, revalidación, aplicación</b>. (1) La estrategia lee candidatos
/// sin bloquear y arma un plan por línea; (2) los saldos del plan se bloquean en el orden del ledger y se vuelve a leer lo disponible;
/// (3) si algo cambió se replanifica, hasta <see cref="MaxRounds"/> vueltas y después 409 <c>wms.outbound.allocation_contended</c>;
/// (4) se aplica en <b>un solo</b> <see cref="LedgerBatch"/> con <see cref="ReservationShift"/>. Nunca se bloquea en el orden de preferencia:
/// reabriría los deadlocks. Corre bajo el candado <c>inventory-document:Order:{id}</c> del llamador y dentro de su transacción.
/// <para>La reserva de demanda de la línea se reduce en lo apartado (<see cref="IDemandReservations.ShrinkAsync"/>): sin eso el resumen de stock
/// contaría lo apartado dos veces (<c>reservado = asignado + demanda restante = pedido</c>).</para>
/// <para>T5b sólo aparta de ubicaciones de picking. Lo que no alcanza queda <c>Short</c> (el reabastecimiento desde reserva es T5d). Una variante
/// por serie no se aparta por ubicación y una por lote sólo aparta saldos con lote: lo que el ledger rechazaría con un código de negocio se
/// resuelve acá como una línea sin stock, nunca como un error que frene la asignación de las demás.</para>
/// </summary>
public sealed class OutboundAllocator(
    IPickCandidateReader candidates,
    IPickAllocationStrategy strategy,
    IVariantProfileRepository profiles,
    IStockReadQueries stockQueries,
    IInventoryLedger ledger,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IClock clock)
{
    public const int MaxRounds = 3;

    /// <summary>Aparta lo que falta de cada línea. Devuelve cuánto se apartó en total (0 si no había nada que apartar o nada disponible).</summary>
    public async Task<decimal> AllocateAsync(OutboundOrder order, LedgerActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(actor);

        var pending = order.Lines
            .Where(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityShort > 0m)
            .OrderBy(line => line.Position)
            .ToList();
        if (pending.Count == 0)
        {
            return 0m;
        }

        var variantIds = pending.Select(line => line.VariantId).Distinct().ToList();
        var rules = await LoadTrackingAsync(order.TenantId, variantIds, cancellationToken);
        var view = await candidates.ReadAsync(order.TenantId, order.WarehouseId, order.OwnerId, variantIds, cancellationToken);

        for (var round = 1; round <= MaxRounds; round++)
        {
            var plan = BuildPlan(order, pending, rules, view);
            if (plan.All(entry => entry.Plan.Slices.Count == 0))
            {
                // Nada que apartar: las líneas quedan Short y no se toca ningún saldo.
                return await ApplyAsync(order, plan, actor, cancellationToken);
            }

            var lockKeys = plan
                .SelectMany(entry => entry.Plan.Slices.Select(slice => KeyOf(order, entry.Line.VariantId, slice)))
                .Distinct()
                .ToList();
            await stockQueries.LockBalancesAsync(order.TenantId, lockKeys, cancellationToken);
            view = await candidates.ReadAsync(order.TenantId, order.WarehouseId, order.OwnerId, variantIds, cancellationToken);
            if (StillHolds(order, plan, view))
            {
                return await ApplyAsync(order, plan, actor, cancellationToken);
            }
        }

        throw new ResourceConflictException(
            WmsErrorCodes.OutboundAllocationContended, "El stock cambió mientras se asignaba el pedido: reintenta.");
    }

    private async Task<Dictionary<Guid, (TrackingPolicy Tracking, bool TracksExpiry)>> LoadTrackingAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var stored = (await profiles.ListAsync(tenantId, variantIds, cancellationToken)).ToDictionary(profile => profile.VariantId);
        var rules = new Dictionary<Guid, (TrackingPolicy, bool)>();
        foreach (var variantId in variantIds)
        {
            var profile = stored.TryGetValue(variantId, out var found)
                ? found
                : await profiles.GetOrCreateDefaultAsync(tenantId, variantId, cancellationToken);
            rules[variantId] = (profile.Tracking, profile.TracksExpiry);
        }

        return rules;
    }

    private List<(OutboundOrderLine Line, AllocationPlan Plan)> BuildPlan(
        OutboundOrder order,
        IReadOnlyList<OutboundOrderLine> pending,
        Dictionary<Guid, (TrackingPolicy Tracking, bool TracksExpiry)> rules,
        IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>> view)
    {
        // Lo que un plan ya tomó no está disponible para la línea siguiente de la misma variante.
        var working = new Dictionary<Guid, List<AllocationCandidate>>();
        var plan = new List<(OutboundOrderLine, AllocationPlan)>();
        foreach (var line in pending)
        {
            var (tracking, tracksExpiry) = rules[line.VariantId];
            if (!working.TryGetValue(line.VariantId, out var pool))
            {
                pool = [.. view.GetValueOrDefault(line.VariantId, [])];
                working[line.VariantId] = pool;
            }

            // Serie: no se aparta por ubicación. Lote: sólo saldos con lote. Sin seguimiento: sólo saldos sin lote.
            var eligible = tracking switch
            {
                TrackingPolicy.Serial => [],
                TrackingPolicy.Lot => pool.Where(candidate => candidate.LotId is not null).ToList(),
                _ => pool.Where(candidate => candidate.LotId is null).ToList(),
            };

            var linePlan = line.QuantityShort > 0m
                ? strategy.Plan(line.QuantityShort, tracksExpiry, order.OwnerId, eligible)
                : new AllocationPlan([]);
            plan.Add((line, linePlan));
            foreach (var slice in linePlan.Slices)
            {
                var index = pool.FindIndex(candidate => candidate.LocationId == slice.LocationId && candidate.LotId == slice.LotId);
                pool[index] = pool[index] with { Available = pool[index].Available - slice.Quantity };
            }
        }

        return plan;
    }

    // Con los saldos ya bloqueados, lo que el plan toma de cada clave sigue cabiendo en lo disponible que se acaba de leer.
    private static bool StillHolds(
        OutboundOrder order,
        IReadOnlyList<(OutboundOrderLine Line, AllocationPlan Plan)> plan,
        IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>> fresh)
    {
        var needed = new Dictionary<(Guid Variant, Guid Location, Guid? Lot), decimal>();
        foreach (var (line, linePlan) in plan)
        {
            foreach (var slice in linePlan.Slices)
            {
                var key = (line.VariantId, slice.LocationId, slice.LotId);
                needed[key] = needed.GetValueOrDefault(key) + slice.Quantity;
            }
        }

        return needed.All(pair =>
            fresh.GetValueOrDefault(pair.Key.Variant, [])
                .Where(candidate => candidate.LocationId == pair.Key.Location
                    && candidate.LotId == pair.Key.Lot
                    && candidate.OwnerId == order.OwnerId)
                .Sum(candidate => candidate.Available) >= pair.Value);
    }

    private async Task<decimal> ApplyAsync(
        OutboundOrder order,
        IReadOnlyList<(OutboundOrderLine Line, AllocationPlan Plan)> plan,
        LedgerActor actor,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var shifts = new Dictionary<StockKey, decimal>();
        var results = new List<OutboundLineAllocation>();
        foreach (var (line, linePlan) in plan)
        {
            foreach (var slice in linePlan.Slices)
            {
                reservations.AddLocated(Reservation.OpenLocated(
                    order.TenantId,
                    order.OwnerId,
                    order.WarehouseId,
                    line.VariantId,
                    slice.LocationId,
                    slice.LotId is { } lotId ? new LotId(lotId) : null,
                    slice.Quantity,
                    InventoryDocumentTypes.Order,
                    order.OrderId,
                    line.OrderLineId,
                    now));
                var key = KeyOf(order, line.VariantId, slice);
                shifts[key] = shifts.GetValueOrDefault(key) + slice.Quantity;
            }

            var allocated = linePlan.PickableQuantity;
            if (allocated > 0m)
            {
                await demandReservations.ShrinkAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, line.OrderLineId, allocated, cancellationToken);
            }

            results.Add(new OutboundLineAllocation(line.Id, allocated, 0m));
        }

        order.ApplyAllocationPass(results);
        if (shifts.Count > 0)
        {
            var batchId = Guid.CreateVersion7();
            await ledger.PostAsync(
                new LedgerBatch(
                    order.TenantId,
                    batchId,
                    $"outbound-allocate:{order.Id:N}:{batchId:N}",
                    actor,
                    [],
                    [.. shifts.Select(pair => new ReservationShift(pair.Key, pair.Value))]),
                cancellationToken);
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);
        return shifts.Values.Sum();
    }

    private static StockKey KeyOf(OutboundOrder order, Guid variantId, AllocationSlice slice) =>
        new(order.OwnerId, slice.LocationId, variantId, slice.LotId, StockStatus.Available);
}
