using BuildingBlocks.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// La asignación del pedido de salida (spec T5 §5.4): <b>plan, bloqueo en orden, revalidación, aplicación</b>. (1) La estrategia lee candidatos
/// sin bloquear y arma un plan por línea; (2) los saldos del plan se bloquean en el orden del ledger y se vuelve a leer lo disponible;
/// (3) si algo cambió se replanifica, hasta <see cref="MaxRounds"/> vueltas y después 409 <c>wms.outbound.allocation_contended</c>;
/// (4) se aplica en <b>un solo</b> <see cref="LedgerBatch"/> con <see cref="ReservationShift"/>. Nunca se bloquea en el orden de preferencia:
/// reabriría los deadlocks. Corre bajo el candado <c>inventory-document:Order:{id}</c> del llamador y dentro de su transacción.
/// <para>La reserva de demanda de la línea se reduce en lo apartado (<see cref="IDemandReservations.ShrinkAsync"/>): sin eso el resumen de stock
/// contaría lo apartado dos veces (<c>reservado = asignado + demanda restante = pedido</c>).</para>
/// <para>Lo que falta en picking se aparta en la <b>reserva</b> y genera un <c>Replenish</c> (T5d, spec §5.5): <b>una tarea por línea del
/// pedido</b>, una línea de tarea por cada clave de reserva de donde sale, al bin de picking que escoge <see cref="IPickCandidateReader.FindPickingBinsAsync"/>.
/// La asignación queda en el bin de reserva (así otro pedido no la toma) y viaja con la mercancía al confirmar. Lo apartado en reserva es
/// <c>awaiting</c> de la línea. Las tareas se numeran con <c>task-seq</c> <b>antes</b> de bloquear los saldos (§6.6: numeraciones antes que saldos) y el
/// lock de la numeración queda tomado: dos pasadas de asignación no numeran a la vez. Una variante sin bin de picking no se repone (queda
/// <c>Short</c>); una por serie se aparta como una sin lote (spec serie §6.3); una por lote sólo aparta saldos con lote: lo que el ledger rechazaría
/// con un código de negocio se resuelve acá como una línea sin stock, nunca como un error que frene la asignación de las demás.</para>
/// <para><b>Riesgo conocido (no cambia en T5d):</b> las vueltas 2 y 3 conservan los bloqueos de la vuelta anterior; con el trabajador del
/// inventario como llamador un deadlock raro es alcanzable. Se resuelve con el 40P01 de la base y un reintento del mensaje.</para>
/// </summary>
public sealed class OutboundAllocator(
    IPickCandidateReader candidates,
    IPickAllocationStrategy strategy,
    IVariantProfileRepository profiles,
    IStockReadQueries stockQueries,
    IInventoryLedger ledger,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IWarehouseTaskRepository tasks,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay,
    OutboundPickPlanner pickPlanner,
    IClock clock)
{
    public const int MaxRounds = 3;

    /// <summary>Aparta lo que falta de cada línea. Devuelve cuánto se apartó en total (0 si no había nada que apartar o nada disponible).
    /// <paramref name="releases"/> son asignaciones que quien llama soltó antes (la reposición quedó corta o se canceló): sus
    /// <see cref="ReservationShift"/> negativos viajan en el mismo lote del ledger, porque una transacción llama al ledger una sola vez. El plan
    /// <b>no vuelve a pedir esas ubicaciones para esa variante</b>: es de donde acaba de llegar un faltante (el saldo todavía lo muestra; la
    /// diferencia la propone el conteo), y volver a pedirles lo mismo sería repetir la tarea que falló. «Otro <c>Replenish</c> desde otra
    /// reserva, o <c>Short</c>» (spec T5 §5.5).</summary>
    public async Task<decimal> AllocateAsync(
        OutboundOrder order,
        LedgerActor actor,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<StockKey, decimal>? releases = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(actor);
        var released = releases ?? new Dictionary<StockKey, decimal>();
        var skipped = released.Keys.Select(key => (key.LocationId, key.VariantId)).ToHashSet();

        var pending = order.Lines
            .Where(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityShort > 0m)
            .OrderBy(line => line.Position)
            .ToList();

        // T6 §5.6.5: sin Pick abierto, el planificador puede crear uno al final; su número va en la misma numeración que los Replenish, antes de
        // bloquear saldos. Se consulta antes de bloquear nada. Numerar no deja huecos (cuenta filas): un número que no se usa no se pierde.
        var needsPickNumber = await tasks.FindOpenPickIdAsync(order.TenantId, order.Id, cancellationToken) is null;
        if (pending.Count == 0)
        {
            return released.Count == 0
                ? 0m
                : await ApplyAsync(order, [], await NumbersAsync(order, 0, needsPickNumber, cancellationToken), actor, released, cancellationToken);
        }

        var variantIds = pending.Select(line => line.VariantId).Distinct().ToList();
        var rules = await LoadTrackingAsync(order.TenantId, variantIds, cancellationToken);
        var view = await candidates.ReadAsync(order.TenantId, order.WarehouseId, order.OwnerId, variantIds, cancellationToken);
        var bins = await candidates.FindPickingBinsAsync(order.TenantId, order.WarehouseId, order.OwnerId, variantIds, cancellationToken);

        // El "hoy" de la empresa (su huso, no UTC): un lote vencido ayer no se aparta (owner, 2026-11-29).
        var today = await numberingDay.OfAsync(order.TenantId, clock.UtcNow, cancellationToken);

        for (var round = 1; round <= MaxRounds; round++)
        {
            var plan = BuildPlan(order, pending, rules, view, bins, skipped, today);
            if (plan.All(entry => entry.Plan.Slices.Count == 0))
            {
                // Nada que apartar: las líneas quedan Short y no se toca ningún saldo (salvo lo que quien llama soltó).
                return await ApplyAsync(
                    order, plan, await NumbersAsync(order, 0, needsPickNumber, cancellationToken), actor, released, cancellationToken);
            }

            // §6.6: la numeración de tareas va antes que los saldos. Un solo lock para todas las tareas de esta vuelta (y el Pick, T6 §5.6.5).
            var replenishing = plan.Count(entry => entry.Plan.ReserveQuantity > 0m);
            var numbers = await NumbersAsync(order, replenishing, needsPickNumber, cancellationToken);

            var lockKeys = plan
                .SelectMany(entry => entry.Plan.Slices.Select(slice => KeyOf(order, entry.Line.VariantId, slice)))
                .Concat(released.Keys)
                .Distinct()
                .ToList();
            await stockQueries.LockBalancesAsync(order.TenantId, lockKeys, cancellationToken);
            view = await candidates.ReadAsync(order.TenantId, order.WarehouseId, order.OwnerId, variantIds, cancellationToken);
            if (StillHolds(order, plan, view))
            {
                return await ApplyAsync(order, plan, numbers, actor, released, cancellationToken, bins);
            }
        }

        throw new ResourceConflictException(
            WmsErrorCodes.OutboundAllocationContended, "El stock cambió mientras se asignaba el pedido: reintenta.");
    }

    // Los números de los Replenish de la pasada y, al final, el del Pick que el planificador crearía. La numeración cuenta filas guardadas: una
    // tarea que esta transacción ya agregó (el Count que deja un faltante) tiene que estar enviada antes, o recibiría el mismo número.
    private async Task<IReadOnlyList<string>> NumbersAsync(
        OutboundOrder order, int replenishing, bool needsPickNumber, CancellationToken cancellationToken)
    {
        var count = replenishing + (needsPickNumber ? 1 : 0);
        if (count == 0)
        {
            return [];
        }

        await unitOfWork.FlushAsync(cancellationToken);
        return await tasks.NextNumbersAsync(
            order.TenantId, await numberingDay.OfAsync(order.TenantId, clock.UtcNow, cancellationToken), count, cancellationToken);
    }

    private async Task<Dictionary<Guid, (TrackingPolicy Tracking, bool TracksExpiry, int Precision)>> LoadTrackingAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var stored = (await profiles.ListAsync(tenantId, variantIds, cancellationToken)).ToDictionary(profile => profile.VariantId);
        var rules = new Dictionary<Guid, (TrackingPolicy, bool, int)>();
        foreach (var variantId in variantIds)
        {
            var profile = stored.TryGetValue(variantId, out var found)
                ? found
                : await profiles.GetOrCreateDefaultAsync(tenantId, variantId, cancellationToken);
            rules[variantId] = (profile.Tracking, profile.TracksExpiry, profile.BaseUomPrecision);
        }

        return rules;
    }

    private List<(OutboundOrderLine Line, AllocationPlan Plan)> BuildPlan(
        OutboundOrder order,
        IReadOnlyList<OutboundOrderLine> pending,
        Dictionary<Guid, (TrackingPolicy Tracking, bool TracksExpiry, int Precision)> rules,
        IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>> view,
        IReadOnlyDictionary<Guid, Guid> bins,
        HashSet<(Guid LocationId, Guid VariantId)> skipped,
        DateOnly today)
    {
        // Lo que un plan ya tomó no está disponible para la línea siguiente de la misma variante.
        var working = new Dictionary<Guid, List<AllocationCandidate>>();
        var plan = new List<(OutboundOrderLine, AllocationPlan)>();
        foreach (var line in pending)
        {
            var (tracking, tracksExpiry, precision) = rules[line.VariantId];
            if (!working.TryGetValue(line.VariantId, out var pool))
            {
                pool = [.. view.GetValueOrDefault(line.VariantId, [])];
                working[line.VariantId] = pool;
            }

            // Lote: sólo saldos con lote. Sin seguimiento y serie (spec serie §6.3: la reserva es por cantidad sobre la clave del bin; la serie
            // se escanea al tomar): sólo saldos sin lote. Sin bin de picking al que reponer la variante, la reserva no es una opción.
            var reposable = bins.ContainsKey(line.VariantId);
            var usable = pool
                .Where(candidate => (candidate.Kind == AllocationLocationKind.Pickable || reposable)
                    && !skipped.Contains((candidate.LocationId, line.VariantId)))
                .ToList();
            var eligible = tracking switch
            {
                TrackingPolicy.Lot => usable.Where(candidate => candidate.LotId is not null).ToList(),
                _ => usable.Where(candidate => candidate.LotId is null).ToList(),
            };

            // Riesgo T8 #7: se aparta sólo lo que la variante admite (BaseUomPrecision), truncado como en el CrossDockPlanner. Una reserva con
            // más decimales dejaría un Pick que el ledger rechaza (wms.uom.precision_exceeded); la fracción queda como faltante.
            var wanted = decimal.Round(line.QuantityShort, precision, MidpointRounding.ToZero);
            var linePlan = wanted > 0m
                ? strategy.Plan(wanted, tracksExpiry, order.OwnerId, eligible, today)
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
        IReadOnlyList<string> numbers,
        LedgerActor actor,
        IReadOnlyDictionary<StockKey, decimal> released,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<Guid, Guid>? bins = null)
    {
        var now = clock.UtcNow;
        var shifts = new Dictionary<StockKey, decimal>();
        foreach (var (key, quantity) in released)
        {
            shifts[key] = shifts.GetValueOrDefault(key) - Math.Abs(quantity);
        }

        var results = new List<OutboundLineAllocation>();
        var applied = 0m;
        var numberIndex = 0;
        foreach (var (line, linePlan) in plan)
        {
            var replenishLines = new List<WarehouseTaskLine>();
            foreach (var slice in linePlan.Slices)
            {
                var reservation = Reservation.OpenLocated(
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
                    now);
                reservations.AddLocated(reservation);
                var key = KeyOf(order, line.VariantId, slice);
                shifts[key] = shifts.GetValueOrDefault(key) + slice.Quantity;

                if (slice.Kind == AllocationLocationKind.Reserve)
                {
                    // La asignación se queda en el bin de reserva y viaja con la mercancía al picking que escogió la estrategia.
                    replenishLines.Add(WarehouseTaskLine.Create(
                        line.VariantId,
                        slice.LotId is { } lot ? new LotId(lot) : null,
                        StockStatus.Available,
                        new LocationId(slice.LocationId),
                        new LocationId(bins![line.VariantId]),
                        slice.Quantity,
                        reservation.Id));
                }
            }

            if (replenishLines.Count > 0)
            {
                tasks.Add(WarehouseTask.CreateReplenish(
                    order.TenantId,
                    numbers[numberIndex++],
                    new WarehouseId(order.WarehouseId),
                    new OwnerId(order.OwnerId),
                    replenishLines,
                    order.Id,
                    now));
            }

            // Todo lo apartado por ubicación deja de contar como demanda, esté en picking o esperando reposición.
            var covered = linePlan.TotalQuantity;
            if (covered > 0m)
            {
                await demandReservations.ShrinkAsync(order.TenantId, InventoryDocumentTypes.Order, order.OrderId, line.OrderLineId, covered, cancellationToken);
            }

            applied += covered;
            results.Add(new OutboundLineAllocation(line.Id, linePlan.PickableQuantity, linePlan.ReserveQuantity));
        }

        if (results.Count > 0)
        {
            order.ApplyAllocationPass(results);
        }

        var net = shifts.Where(pair => pair.Value != 0m).ToList();
        if (net.Count > 0)
        {
            var batchId = Guid.CreateVersion7();
            await ledger.PostAsync(
                new LedgerBatch(
                    order.TenantId,
                    batchId,
                    $"outbound-allocate:{order.Id:N}:{batchId:N}",
                    actor,
                    [],
                    [.. net.Select(pair => new ReservationShift(pair.Key, pair.Value))]),
                cancellationToken);
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);

        // T6 §5.6: lo apartado en picking pasa al Pick del pedido (agrega al abierto o crea uno con el número que sobró de la pasada).
        await pickPlanner.SyncAsync(order, numberIndex < numbers.Count ? numbers[numberIndex] : null, now, cancellationToken);
        return applied;
    }

    private static StockKey KeyOf(OutboundOrder order, Guid variantId, AllocationSlice slice) =>
        new(order.OwnerId, slice.LocationId, variantId, slice.LotId, StockStatus.Available);
}
