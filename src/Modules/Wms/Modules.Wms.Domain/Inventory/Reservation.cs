namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// Reserva de stock para una demanda, en dos niveles sobre la misma tabla (inventario básico §5.4). La <b>reserva de demanda</b> es
/// por bodega, variante y dueño, <b>sin ubicación</b>: no toca <c>StockBalance.Reserved</c>, así que nunca frena un movimiento. La
/// <b>asignación</b> (T5) lleva <c>LocationId</c> y es la que suma en el saldo.
/// </summary>
public sealed class Reservation
{
    private Reservation()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    /// <summary>Nulo en la reserva de demanda; con valor en la asignación por ubicación (T5).</summary>
    public Guid? LocationId { get; private set; }

    public LotId? LotId { get; private set; }

    /// <summary>Spec T7 §5.3.5 (D-8): la placa en la que está la asignación (<c>null</c>: suelta). Es parte de la clave del saldo que la
    /// guarda, así que el ledger la compara al llevarla.</summary>
    public Guid? HandlingUnitId { get; private set; }

    public decimal Quantity { get; private set; }

    public string DemandType { get; private set; } = string.Empty;

    public Guid DemandId { get; private set; }

    public Guid? DemandLineId { get; private set; }

    public ReservationStatus Status { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Abre la reserva de demanda de una línea de documento. Sin ubicación y sin lote.</summary>
    public static Reservation OpenDemand(
        Guid tenantId,
        Guid ownerId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        string demandType,
        Guid demandId,
        Guid demandLineId,
        DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantity, 0m);
        ArgumentException.ThrowIfNullOrWhiteSpace(demandType);

        return new Reservation
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            OwnerId = ownerId,
            WarehouseId = warehouseId,
            VariantId = variantId,
            LocationId = null,
            LotId = null,
            Quantity = quantity,
            DemandType = demandType,
            DemandId = demandId,
            DemandLineId = demandLineId,
            Status = ReservationStatus.Open,
            CreatedAt = now,
        };
    }

    /// <summary>Abre la <b>asignación</b> de una línea de documento en una ubicación (y lote) concretos (T5, D-11). A diferencia de la de
    /// demanda, ésta suma en <c>StockBalance.Reserved</c> y la escribe el ledger con un <c>ReservationShift</c>.</summary>
    public static Reservation OpenLocated(
        Guid tenantId,
        Guid ownerId,
        Guid warehouseId,
        Guid variantId,
        Guid locationId,
        LotId? lotId,
        decimal quantity,
        string demandType,
        Guid demandId,
        Guid demandLineId,
        DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantity, 0m);
        ArgumentException.ThrowIfNullOrWhiteSpace(demandType);
        if (locationId == Guid.Empty)
        {
            throw new ArgumentException("A located reservation needs a location.", nameof(locationId));
        }

        return new Reservation
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            OwnerId = ownerId,
            WarehouseId = warehouseId,
            VariantId = variantId,
            LocationId = locationId,
            LotId = lotId,
            Quantity = quantity,
            DemandType = demandType,
            DemandId = demandId,
            DemandLineId = demandLineId,
            Status = ReservationStatus.Open,
            CreatedAt = now,
        };
    }

    /// <summary>La asignación viaja con la mercancía a otra ubicación, o a otra placa dentro de la misma (spec T7 §5.3.5): la fila conserva su
    /// id (es lo que enlaza la línea de la tarea). La llama el ledger en la misma transacción que mueve <c>reserved</c> de un saldo al otro.
    /// <paramref name="handlingUnitId"/> es la placa de destino (<c>null</c>: suelta).</summary>
    public void TravelTo(Guid locationId, Guid? handlingUnitId = null)
    {
        if (LocationId is null)
        {
            throw new InvalidOperationException("A demand reservation has no location to travel from.");
        }

        if (Status != ReservationStatus.Open)
        {
            throw new InvalidOperationException($"Only an open reservation can travel; this one is {Status}.");
        }

        if (locationId == Guid.Empty || (locationId == LocationId && handlingUnitId == HandlingUnitId))
        {
            throw new ArgumentException("A reservation travels to a different location or handling unit.", nameof(locationId));
        }

        LocationId = locationId;
        HandlingUnitId = handlingUnitId;
    }

    /// <summary>Una confirmación parcial: esta fila se queda con <paramref name="quantity"/> (lo que viaja) y el resto sigue en el origen
    /// como una asignación nueva, que se devuelve para que quien llama la persista.</summary>
    public Reservation Split(decimal quantity)
    {
        if (Status != ReservationStatus.Open)
        {
            throw new InvalidOperationException($"Only an open reservation can be split; this one is {Status}.");
        }

        if (LocationId is null)
        {
            throw new InvalidOperationException("Only a located reservation can be split.");
        }

        if (quantity <= 0m || quantity >= Quantity)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "A split keeps a positive part and leaves a positive rest.");
        }

        var rest = new Reservation
        {
            Id = Guid.CreateVersion7(),
            TenantId = TenantId,
            OwnerId = OwnerId,
            WarehouseId = WarehouseId,
            VariantId = VariantId,
            LocationId = LocationId,
            LotId = LotId,
            HandlingUnitId = HandlingUnitId,
            Quantity = Quantity - quantity,
            DemandType = DemandType,
            DemandId = DemandId,
            DemandLineId = DemandLineId,
            Status = ReservationStatus.Open,
            ExpiresAt = ExpiresAt,
            CreatedAt = CreatedAt,
        };
        Quantity = quantity;
        return rest;
    }

    /// <summary>La libera: el documento se editó, se anuló o ya no hay nada que apartar.</summary>
    public void Close() => Transition(ReservationStatus.Released);

    /// <summary>La consume: la mercancía salió y la reserva cumplió su trabajo.</summary>
    public void Consume() => Transition(ReservationStatus.Consumed);

    private void Transition(ReservationStatus next)
    {
        if (Status != ReservationStatus.Open)
        {
            throw new InvalidOperationException($"Only an open reservation can become {next}; this one is {Status}.");
        }

        Status = next;
    }
}
