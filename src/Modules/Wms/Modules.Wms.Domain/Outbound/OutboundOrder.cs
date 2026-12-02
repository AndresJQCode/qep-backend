using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Outbound;

/// <summary>Una línea del pedido tal como llega de Quotations. <see cref="IsPhysical"/> falso (servicio) o sin variante no entra al pedido
/// de salida: no hay nada que sacar de la bodega.</summary>
public sealed record OutboundLineSnapshot(Guid OrderLineId, Guid? VariantId, decimal Quantity, bool IsPhysical);

/// <summary>Lo que una pasada de asignación apartó para una línea (<c>Added</c>) y lo que quedó cubierto por un reabastecimiento.</summary>
public sealed record OutboundLineAllocation(Guid LineId, decimal AllocatedAdded, decimal AwaitingAdded);

/// <summary>Lo que cerrar un <c>Replenish</c> le hace a una línea del pedido (spec T5 §5.5): <c>Confirmed</c> llegó al bin de picking con su
/// asignación (pasa a asignado) y <c>Released</c> es lo que la tarea cubría y ya no espera (todo lo planeado de sus líneas).</summary>
public sealed record OutboundLineReplenishment(Guid LineId, decimal Confirmed, decimal Released);

/// <summary>Lo asignado que una línea suelta sin haberlo tomado (T6 §5.7, V-9): faltante de picking, línea o tarea cancelada.</summary>
public sealed record OutboundLineRelease(Guid LineId, decimal Quantity);

/// <summary>Una acción que el estado del pedido no admite (<c>wms.outbound.invalid_transition</c>, 422): lleva el estado de partida y la acción.</summary>
public sealed class OutboundTransitionException(string from, string action)
    : DomainException(WmsErrorCodes.OutboundInvalidTransition, $"El pedido de salida está en estado {from} y no admite la acción '{action}'."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["from"] = from,
        ["action"] = action,
    };
}

/// <summary>
/// La foto del pedido en una bodega, creada al liberar (spec T5 §5.2). Puro: no conoce tareas ni ubicaciones. El estado sale de las
/// líneas (<see cref="Recompute"/>), nunca se asigna a mano.
/// </summary>
public sealed class OutboundOrder
{
    private readonly List<OutboundOrderLine> _lines = [];

    private OutboundOrder()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid OwnerId { get; private set; }

    /// <summary>El pedido en Quotations; sin FK entre módulos.</summary>
    public Guid OrderId { get; private set; }

    public string OrderNumber { get; private set; } = string.Empty;

    public string? CustomerName { get; private set; }

    public string? CarrierName { get; private set; }

    public string Source { get; private set; } = string.Empty;

    public long SourceVersion { get; private set; }

    public DateTimeOffset? SourceChangedAt { get; private set; }

    public OutboundOrderStatus Status { get; private set; }

    public DateTimeOffset? DueAt { get; private set; }

    public OutboundReleaseVia ReleasedVia { get; private set; }

    /// <summary><c>Guid.Empty</c> es el sistema (la liberación por regla).</summary>
    public Guid ReleasedBy { get; private set; }

    public DateTimeOffset ReleasedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public string? CancelReason { get; private set; }

    /// <summary>T7 §5.4: cuándo terminó el empaque (<c>finish</c>).</summary>
    public DateTimeOffset? PackedAt { get; private set; }

    /// <summary>T7 §5.4: la membresía que terminó el empaque.</summary>
    public Guid? PackedBy { get; private set; }

    /// <summary>T7 §5.8: cuándo salió de la bodega (despacho).</summary>
    public DateTimeOffset? ShippedAt { get; private set; }

    /// <summary>T7 §5.8: la membresía que despachó.</summary>
    public Guid? ShippedBy { get; private set; }

    /// <summary>T7 §5.8: la guía de la transportadora, si el despacho la trajo.</summary>
    public string? TrackingNumber { get; private set; }

    /// <summary>T7 §5.9: el supervisor aceptó despachar con menos de lo pedido (<c>accept-short</c>).</summary>
    public bool Partial { get; private set; }

    public const int TrackingNumberMaxLength = 64;

    public const int CarrierNameMaxLength = 120;

    public long Version { get; private set; }

    public IReadOnlyList<OutboundOrderLine> Lines => _lines;

    public bool SourceChanged => SourceChangedAt is not null;

    public static OutboundOrder Release(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        Guid orderId,
        string orderNumber,
        string? customerName,
        string? carrierName,
        string source,
        long sourceVersion,
        DateTimeOffset? dueAt,
        OutboundReleaseVia via,
        Guid releasedBy,
        IReadOnlyList<OutboundLineSnapshot> lines,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderNumber);
        ArgumentNullException.ThrowIfNull(lines);
        if (!OutboundSources.TryParse(source, out var knownSource))
        {
            throw new ArgumentException($"'{source}' is not an outbound source.", nameof(source));
        }

        var physical = lines.Where(line => line.IsPhysical && line.VariantId is not null && line.Quantity > 0m).ToList();
        if (physical.Count == 0)
        {
            throw new WmsDomainException(WmsErrorCodes.OutboundNoPhysicalLines, "El pedido no tiene líneas físicas con variante que sacar de la bodega.");
        }

        var order = new OutboundOrder
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            WarehouseId = warehouseId,
            OwnerId = ownerId,
            OrderId = orderId,
            OrderNumber = orderNumber,
            CustomerName = customerName,
            CarrierName = carrierName,
            Source = knownSource,
            SourceVersion = sourceVersion,
            Status = OutboundOrderStatus.Pending,
            DueAt = dueAt?.ToUniversalTime(),
            ReleasedVia = via,
            ReleasedBy = releasedBy,
            ReleasedAt = now,
            Version = 1,
        };
        var position = 0;
        foreach (var line in physical)
        {
            order._lines.Add(OutboundOrderLine.Create(order.Id, ++position, line.OrderLineId, line.VariantId!.Value, line.Quantity));
        }

        return order;
    }

    /// <summary>Revisión final T7 B2: alguna línea activa tiene algo asignado (lo único que un despacho parcial puede llevar).</summary>
    private bool HasSomethingAllocated => _lines.Any(line => line.LineStatus != OutboundLineStatus.Cancelled && line.QuantityAllocated > 0m);

    /// <summary>Las acciones sin saber el interruptor del despacho parcial (apagado): <see cref="ActionsWith"/>.</summary>
    public IReadOnlyList<OutboundAction> AllowedActions => ActionsWith(partialDispatchEnabled: false);

    /// <summary>T7 §6.3: <c>AcceptShort</c> sólo con el pedido <c>Short</c> y el despacho parcial encendido (D-12: apagado, el pedido corto espera
    /// stock o se cancela a mano) y algo asignado (revisión final T7 B2: renunciar a todo dejaría el pedido <c>Picked</c> y vacío); <c>Dispatch</c>
    /// desde <c>Packed</c> o <c>Staged</c>; <c>Shipped</c> no admite nada.</summary>
    public IReadOnlyList<OutboundAction> ActionsWith(bool partialDispatchEnabled) => Status switch
    {
        OutboundOrderStatus.Short when partialDispatchEnabled && HasSomethingAllocated => [OutboundAction.Allocate, OutboundAction.Cancel, OutboundAction.AcceptShort],
        OutboundOrderStatus.Pending or OutboundOrderStatus.Short => [OutboundAction.Allocate, OutboundAction.Cancel],
        OutboundOrderStatus.Allocated or OutboundOrderStatus.Picking or OutboundOrderStatus.Picked => [OutboundAction.Cancel],
        OutboundOrderStatus.Packed or OutboundOrderStatus.Staged => [OutboundAction.Cancel, OutboundAction.Dispatch],
        _ => [],
    };

    public void EnsureCanAllocate()
    {
        if (Status is not (OutboundOrderStatus.Pending or OutboundOrderStatus.Short))
        {
            throw new OutboundTransitionException(Status.ToString(), nameof(OutboundAction.Allocate));
        }
    }

    /// <summary>Aplica una pasada de asignación: suma lo apartado y lo que espera reposición, fija el estado de cada línea y recalcula el pedido.
    /// Una línea que tras la pasada sigue sin cubrirse queda <see cref="OutboundLineStatus.Short"/>.</summary>
    public void ApplyAllocationPass(IReadOnlyList<OutboundLineAllocation> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        EnsureCanAllocate();

        foreach (var result in results)
        {
            var line = _lines.Single(candidate => candidate.Id == result.LineId);
            line.ApplyPass(result.AllocatedAdded, result.AwaitingAdded);
        }

        // Una línea que no figuraba en la pasada (nada que apartar) conserva su estado.
        Recompute();
        Version++;
    }

    /// <summary>Cierra un reabastecimiento (spec T5 §5.5): lo confirmado pasa a asignado en picking y lo que la tarea cubría deja de esperar. Una
    /// línea que queda con algo sin cubrir (la reposición quedó corta o se canceló) queda <c>Short</c> y el pedido <c>Short</c>: quien llama corre
    /// la estrategia otra vez sobre lo que falta. Un pedido cancelado no se toca.</summary>
    public void ApplyReplenishment(IReadOnlyList<OutboundLineReplenishment> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        foreach (var result in results)
        {
            _lines.Single(candidate => candidate.Id == result.LineId).ApplyReplenished(result.Confirmed, result.Released);
        }

        Recompute();
        Version++;
    }

    /// <summary>Cierra un <c>CrossDock</c> (spec T8 §5.5): como <see cref="ApplyReplenishment"/>, pero lo confirmado <b>llegó a empaque</b>, así que
    /// además de pasar a asignado cuenta como entregado (con las guardas de <see cref="ApplyPicked"/>). Un pedido cancelado no se toca. Uno
    /// empacado, alistado o despachado no puede tener un <c>CrossDock</c> abierto (no admite estar corto): es un defecto del llamador.</summary>
    public void ApplyCrossDock(IReadOnlyList<OutboundLineReplenishment> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        if (Status is OutboundOrderStatus.Packed or OutboundOrderStatus.Staged or OutboundOrderStatus.Shipped)
        {
            throw new InvalidOperationException($"Outbound order {Id} is {Status}: it cannot have an open cross-dock.");
        }

        foreach (var result in results)
        {
            var line = _lines.Single(candidate => candidate.Id == result.LineId);
            line.ApplyReplenished(result.Confirmed, result.Released);
            if (result.Confirmed > 0m)
            {
                line.ApplyPicked(result.Confirmed);
            }
        }

        Recompute(anyTaken: results.Any(result => result.Confirmed > 0m));
        Version++;
    }

    /// <summary>El estado del pedido sale de sus líneas: alguna <c>Short</c> es <c>Short</c>; todas entregadas en empaque es <c>Picked</c>; algo
    /// entregado es <c>Picking</c>; todas <c>Allocated</c> es <c>Allocated</c>; el resto (sin asignar o esperando reposición) es <c>Pending</c>.
    /// Lo que está en la mano no se ve desde acá: lo informa quien conoce el <c>Pick</c> con <see cref="ObservePicking"/>, siempre al final de su
    /// camino. Un pedido cancelado no se recalcula.</summary>
    public void Recompute() => Recompute(anyTaken: false);

    private void Recompute(bool anyTaken)
    {
        // T7 (plan V-3): Packed, Staged y Shipped son estados guardados; las líneas no los explican (las placas no se ven desde acá).
        if (Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed or OutboundOrderStatus.Staged or OutboundOrderStatus.Shipped)
        {
            return;
        }

        var active = _lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled).ToList();
        Status = active.Any(line => line.LineStatus == OutboundLineStatus.Short)
            ? OutboundOrderStatus.Short
            : active.Count > 0 && active.All(line => line.QuantityPicked >= line.QuantityEffective)
                ? OutboundOrderStatus.Picked
                : anyTaken || active.Any(line => line.QuantityPicked > 0m)
                    ? OutboundOrderStatus.Picking
                    : active.Count > 0 && active.All(line => line.LineStatus == OutboundLineStatus.Allocated)
                        ? OutboundOrderStatus.Allocated
                        : OutboundOrderStatus.Pending;
    }

    /// <summary>T6 §5.11 (V-9): recalcula sabiendo si el <c>Pick</c> abierto del pedido tiene algo tomado (en la mano o ya entregado). Lo llaman
    /// la toma y el planificador al final de su camino, porque un recálculo sin ese dato (una pasada de asignación) bajaría el pedido de
    /// <c>Picking</c>. Sube la versión sólo si el estado cambió.</summary>
    public void ObservePicking(bool anyTaken)
    {
        var before = Status;
        Recompute(anyTaken);
        if (Status != before)
        {
            Version++;
        }
    }

    /// <summary>T6 §5.11: lo entregado en empaque de una línea (sólo <c>deliver</c> a una estación <c>Packing</c>). Entregar más de lo pedido
    /// es un defecto del llamador.</summary>
    public void ApplyPicked(Guid lineId, decimal quantity)
    {
        if (quantity <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), quantity, "A delivered quantity is positive.");
        }

        if (Status == OutboundOrderStatus.Cancelled)
        {
            throw new InvalidOperationException($"Outbound order {Id} is cancelled: nothing is picked for it.");
        }

        _lines.Single(candidate => candidate.Id == lineId).ApplyPicked(quantity);
        Recompute(anyTaken: true);
        Version++;
    }

    /// <summary>V-9: lo asignado que una línea suelta sin tomarlo baja <c>allocated</c> y la deja <c>Short</c> (lo soltado vuelve a ser demanda),
    /// así que el pedido queda <c>Short</c> y admite asignar otra vez. Quien llama re-asigna (faltante) o no (cancelación del supervisor, D-16).
    /// Un pedido cancelado no se toca.</summary>
    public void ReleaseAllocated(IReadOnlyList<OutboundLineRelease> releases)
    {
        ArgumentNullException.ThrowIfNull(releases);
        if (Status == OutboundOrderStatus.Cancelled || releases.Count == 0)
        {
            return;
        }

        foreach (var release in releases)
        {
            _lines.Single(candidate => candidate.Id == release.LineId).ReleaseAllocated(release.Quantity);
        }

        Recompute();
        Version++;
    }

    /// <summary>T7 §5.4 (plan V-4): lo que faltó en la estación de empaque (un <c>PackShort</c>) ya contaba como entregado. Baja lo entregado y lo
    /// asignado de cada línea, la deja <c>Short</c> (vuelve a ser demanda) y recalcula: el pedido pasa por <c>Short</c>, que admite asignar otra
    /// vez. Soltar más de lo entregado es un defecto del llamador. Un pedido cancelado o empacado no se toca.</summary>
    public void ReleaseFromPacking(IReadOnlyList<OutboundLineRelease> releases)
    {
        ArgumentNullException.ThrowIfNull(releases);
        if (Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed or OutboundOrderStatus.Staged or OutboundOrderStatus.Shipped
            || releases.Count == 0)
        {
            return;
        }

        foreach (var release in releases)
        {
            _lines.Single(candidate => candidate.Id == release.LineId).ReleaseFromPacking(release.Quantity);
        }

        Recompute();
        Version++;
    }

    /// <summary>T7 §5.4 «Cierre del <c>Pack</c>»: el empaque terminó. Sólo desde <c>Picked</c>; <paramref name="packed"/> es lo que cada línea tiene en
    /// placas.</summary>
    public void MarkPacked(IReadOnlyDictionary<Guid, decimal> packed, Guid by, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(packed);
        if (Status != OutboundOrderStatus.Picked)
        {
            throw new OutboundTransitionException(Status.ToString(), "Pack");
        }

        foreach (var line in _lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled))
        {
            line.MarkPacked(packed.GetValueOrDefault(line.Id));
        }

        Status = OutboundOrderStatus.Packed;
        PackedAt = now;
        PackedBy = by;
        Version++;
    }

    /// <summary>T7 §5.7 (D-24): todas las placas están en un carril (el <c>Stage</c> cerró <c>Done</c>). Sólo desde <c>Packed</c>; otro estado no
    /// cambia (un despacho desde la estación ya lo dejó <c>Shipped</c>, una cancelación lo dejó <c>Cancelled</c>).</summary>
    public bool MarkStaged()
    {
        if (Status != OutboundOrderStatus.Packed)
        {
            return false;
        }

        Status = OutboundOrderStatus.Staged;
        Version++;
        return true;
    }

    /// <summary>T7 §5.8: el pedido salió. Sólo desde <c>Packed</c> o <c>Staged</c> (D-11). La transportadora del despacho pisa la de la liberación
    /// si viene.</summary>
    public void MarkShipped(Guid by, string? carrierName, string? trackingNumber, DateTimeOffset now)
    {
        if (Status is not (OutboundOrderStatus.Packed or OutboundOrderStatus.Staged))
        {
            throw new OutboundTransitionException(Status.ToString(), nameof(OutboundAction.Dispatch));
        }

        Status = OutboundOrderStatus.Shipped;
        ShippedAt = now;
        ShippedBy = by;
        CarrierName = string.IsNullOrWhiteSpace(carrierName) ? CarrierName : carrierName.Trim();
        TrackingNumber = string.IsNullOrWhiteSpace(trackingNumber) ? null : trackingNumber.Trim();
        Version++;
    }

    /// <summary>T7 §5.9: el supervisor renuncia a lo que falta. Sólo desde <c>Short</c>. Cada línea activa renuncia a lo que no está asignado
    /// y deja de esperar reposición; el pedido queda <c>Partial</c> y recalcula (<c>Picked</c> si lo que queda ya está en empaque). Devuelve lo
    /// renunciado por línea.</summary>
    public IReadOnlyList<OutboundLineRelease> AcceptShort()
    {
        if (Status != OutboundOrderStatus.Short || !HasSomethingAllocated)
        {
            throw new OutboundTransitionException(Status.ToString(), nameof(OutboundAction.AcceptShort));
        }

        var waived = new List<OutboundLineRelease>();
        foreach (var line in _lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled))
        {
            var quantity = line.Waive();
            if (quantity > 0m)
            {
                waived.Add(new OutboundLineRelease(line.Id, quantity));
            }
        }

        Partial = true;
        Recompute();
        Version++;
        return waived;
    }

    /// <summary>T7 §5.5: el supervisor aceptó el pedido cambiado en Quotations (<c>Accept</c> de <c>OrderChanged</c>). La foto se queda; la versión
    /// vista queda como trazabilidad y el aviso temprano se apaga.</summary>
    public void AcceptSourceVersion(long sourceVersion, DateTimeOffset now)
    {
        _ = now;
        if (Status == OutboundOrderStatus.Cancelled)
        {
            return;
        }

        SourceVersion = Math.Max(SourceVersion, sourceVersion);
        SourceChangedAt = null;
        Version++;
    }

    /// <summary>T7 §5.5 (D-5, <c>Adjust</c> de <c>OrderChanged</c>): la foto toma las líneas físicas de Quotations. Una línea que baja queda con lo nuevo
    /// (quien llama ya soltó lo que sobraba: nunca queda pedido menos de lo entregado), una que desaparece se cancela (sin nada asignado) y una nueva
    /// entra al final; lo que sube queda <c>Short</c> para que el alocador lo pida. La versión vista queda como trazabilidad y el aviso temprano se
    /// apaga. Sólo antes de terminar el empaque. Devuelve, por línea del pedido de Quotations, cuánto más pide ahora (lo que la demanda tiene que
    /// volver a contar).</summary>
    public IReadOnlyDictionary<Guid, decimal> ApplySourceLines(IReadOnlyList<OutboundLineSnapshot> lines, long sourceVersion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        _ = now;
        if (Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed or OutboundOrderStatus.Staged or OutboundOrderStatus.Shipped)
        {
            throw new OutboundTransitionException(Status.ToString(), "Adjust");
        }

        var wanted = lines
            .Where(line => line.IsPhysical && line.VariantId is not null && line.Quantity > 0m)
            .ToDictionary(line => line.OrderLineId);
        var added = new Dictionary<Guid, decimal>();
        foreach (var line in _lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled))
        {
            var quantity = wanted.TryGetValue(line.OrderLineId, out var snapshot) ? snapshot.Quantity : 0m;
            if (quantity > line.QuantityRequested)
            {
                added[line.OrderLineId] = quantity - line.QuantityRequested;
            }

            line.Resize(quantity);
        }

        var position = _lines.Count == 0 ? 0 : _lines.Max(line => line.Position);
        foreach (var snapshot in wanted.Values.Where(snapshot => _lines.All(line => line.OrderLineId != snapshot.OrderLineId)))
        {
            var line = OutboundOrderLine.Create(Id, ++position, snapshot.OrderLineId, snapshot.VariantId!.Value, snapshot.Quantity);
            // Sin nada asignado queda Short: el pedido pasa por Short y el alocador la pide.
            line.Resize(snapshot.Quantity);
            _lines.Add(line);
            added[snapshot.OrderLineId] = snapshot.Quantity;
        }

        SourceVersion = Math.Max(SourceVersion, sourceVersion);
        SourceChangedAt = null;
        Recompute();
        Version++;
        return added;
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        // T7 §5.11: un pedido despachado ya no está en la bodega.
        if (Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Shipped)
        {
            throw new OutboundTransitionException(Status.ToString(), nameof(OutboundAction.Cancel));
        }

        Status = OutboundOrderStatus.Cancelled;
        CancelledAt = now;
        CancelReason = reason;
        foreach (var line in _lines)
        {
            line.Cancel();
        }

        Version++;
    }

    /// <summary>El pedido cambió en Quotations después de liberarlo (D-9): sólo avisa, no cambia lo apartado.</summary>
    public void MarkSourceChanged(long sourceVersion, DateTimeOffset now)
    {
        if (Status == OutboundOrderStatus.Cancelled || sourceVersion <= SourceVersion)
        {
            return;
        }

        SourceVersion = sourceVersion;
        SourceChangedAt = now;
        Version++;
    }
}

public sealed class OutboundOrderLine
{
    private OutboundOrderLine()
    {
    }

    public Guid Id { get; private set; }

    public Guid OutboundOrderId { get; private set; }

    public int Position { get; private set; }

    /// <summary>La línea del pedido en Quotations.</summary>
    public Guid OrderLineId { get; private set; }

    public Guid VariantId { get; private set; }

    public decimal QuantityRequested { get; private set; }

    public decimal QuantityAllocated { get; private set; }

    /// <summary>Cubierta por un reabastecimiento abierto (T5d).</summary>
    public decimal QuantityAwaiting { get; private set; }

    public OutboundLineStatus LineStatus { get; private set; }

    /// <summary>Lo entregado en una estación de empaque (T6 §5.11, D-11). Sigue contando en <see cref="QuantityAllocated"/>: la asignación viajó
    /// con la mercancía hasta empaque.</summary>
    public decimal QuantityPicked { get; private set; }

    /// <summary>T7 §5.4: lo que la línea tiene en placas al terminar el empaque (<c>finish</c>); cero antes.</summary>
    public decimal QuantityPacked { get; private set; }

    /// <summary>T7 §5.9: lo que el supervisor renunció con <c>accept-short</c>; cero antes.</summary>
    public decimal QuantityWaived { get; private set; }

    /// <summary>Lo que la línea va a despachar: lo pedido menos lo renunciado.</summary>
    public decimal QuantityEffective => QuantityRequested - QuantityWaived;

    /// <summary>Nada derivable se guarda: lo que ni está apartado ni viene en camino.</summary>
    public decimal QuantityShort => Math.Max(0m, QuantityEffective - QuantityAllocated - QuantityAwaiting);

    internal static OutboundOrderLine Create(Guid outboundOrderId, int position, Guid orderLineId, Guid variantId, decimal quantity) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            OutboundOrderId = outboundOrderId,
            Position = position,
            OrderLineId = orderLineId,
            VariantId = variantId,
            QuantityRequested = quantity,
            LineStatus = OutboundLineStatus.Pending,
        };

    internal void ApplyPass(decimal allocatedAdded, decimal awaitingAdded)
    {
        QuantityAllocated += allocatedAdded;
        QuantityAwaiting += awaitingAdded;
        LineStatus = StatusOf();
    }

    internal void ApplyReplenished(decimal confirmed, decimal released)
    {
        if (LineStatus == OutboundLineStatus.Cancelled)
        {
            return;
        }

        QuantityAllocated += confirmed;
        QuantityAwaiting = Math.Max(0m, QuantityAwaiting - released);
        LineStatus = StatusOf();
    }

    internal void ApplyPicked(decimal quantity)
    {
        if (LineStatus == OutboundLineStatus.Cancelled || QuantityPicked + quantity > QuantityEffective)
        {
            throw new InvalidOperationException(
                $"Outbound line {Id} cannot take {quantity} more picked: it has {QuantityPicked} of {QuantityRequested} ({LineStatus}).");
        }

        QuantityPicked += quantity;
    }

    internal void ReleaseAllocated(decimal quantity)
    {
        if (LineStatus == OutboundLineStatus.Cancelled)
        {
            return;
        }

        if (quantity <= 0m || quantity > QuantityAllocated - QuantityPicked)
        {
            throw new InvalidOperationException(
                $"Outbound line {Id} cannot release {quantity}: it has {QuantityAllocated} allocated and {QuantityPicked} picked.");
        }

        QuantityAllocated -= quantity;
        LineStatus = StatusOf();
    }

    internal void ReleaseFromPacking(decimal quantity)
    {
        if (LineStatus == OutboundLineStatus.Cancelled)
        {
            return;
        }

        if (quantity <= 0m || quantity > QuantityPicked || quantity > QuantityAllocated)
        {
            throw new InvalidOperationException(
                $"Outbound line {Id} cannot release {quantity} from packing: it has {QuantityPicked} picked and {QuantityAllocated} allocated.");
        }

        QuantityPicked -= quantity;
        QuantityAllocated -= quantity;
        LineStatus = StatusOf();
    }

    internal void MarkPacked(decimal quantity)
    {
        if (quantity < 0m || quantity > QuantityRequested)
        {
            throw new InvalidOperationException($"Outbound line {Id} cannot have {quantity} packed of {QuantityRequested}.");
        }

        QuantityPacked = quantity;
    }

    internal void Cancel()
    {
        LineStatus = OutboundLineStatus.Cancelled;
    }

    /// <summary>T7 §5.5 (<c>Adjust</c>): lo pedido pasa a <paramref name="quantity"/>; cero cancela la línea. Pedir menos de lo entregado o de lo asignado
    /// es un defecto del llamador (tenía que soltarlo antes).</summary>
    internal void Resize(decimal quantity)
    {
        if (quantity < QuantityPicked || quantity < QuantityAllocated)
        {
            throw new InvalidOperationException(
                $"Outbound line {Id} cannot ask {quantity}: it has {QuantityAllocated} allocated and {QuantityPicked} picked.");
        }

        if (quantity == 0m)
        {
            Cancel();
            return;
        }

        QuantityRequested = quantity;
        QuantityWaived = Math.Min(QuantityWaived, quantity);
        LineStatus = StatusOf();
    }

    internal decimal Waive()
    {
        var quantity = Math.Max(0m, QuantityEffective - QuantityAllocated);
        QuantityWaived += quantity;
        QuantityAwaiting = 0m;
        LineStatus = StatusOf();
        return quantity;
    }

    private OutboundLineStatus StatusOf() =>
        QuantityAllocated >= QuantityEffective
            ? OutboundLineStatus.Allocated
            : QuantityAllocated + QuantityAwaiting >= QuantityEffective ? OutboundLineStatus.Awaiting : OutboundLineStatus.Short;
}
