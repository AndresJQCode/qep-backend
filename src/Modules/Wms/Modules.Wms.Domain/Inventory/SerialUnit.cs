namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// Una unidad con número de serie. Su ubicación, estado y placa actuales los mueve sólo el ledger (spec serie §5.2 y §5.3): es la única
/// fuente de verdad de dónde está cada serie, y el saldo de la variante sólo dice cuántas hay.
/// </summary>
public sealed class SerialUnit
{
    /// <summary>El largo de <c>serial_units.serial</c> (<c>varchar(128)</c>).</summary>
    public const int MaxLength = 128;

    private SerialUnit()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid VariantId { get; private set; }

    public string Serial { get; private set; } = string.Empty;

    public Guid CurrentLocationId { get; private set; }

    public StockStatus Status { get; private set; }

    /// <summary>Spec serie §5.2 (D-2): la placa en la que está; <c>null</c> es suelta.</summary>
    public Guid? HandlingUnitId { get; private set; }

    /// <summary>Siempre nulo para las series nuevas: serie y lote no se combinan (<see cref="TrackingPolicy"/> es una sola).</summary>
    public LotId? LotId { get; private set; }

    /// <summary>Spec serie §5.2: nace suelta en la ubicación virtual de origen (<c>SUPPLIER</c> al recibir, <c>ADJUSTMENT</c> en el alta
    /// manual) y el ledger la mueve al destino en el mismo lote.</summary>
    public static SerialUnit Register(Guid tenantId, Guid ownerId, Guid variantId, string serial, Guid locationId, StockStatus status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        var trimmed = serial.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException($"A serial has at most {MaxLength} characters.", nameof(serial));
        }

        return new SerialUnit
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            OwnerId = ownerId,
            VariantId = variantId,
            Serial = trimmed,
            CurrentLocationId = locationId,
            Status = status,
        };
    }

    internal void MoveTo(Guid locationId, StockStatus status, Guid? handlingUnitId)
    {
        CurrentLocationId = locationId;
        Status = status;
        HandlingUnitId = handlingUnitId;
    }

    /// <summary>Spec serie §5.3 (D-8): una serie devuelta o dada de baja que vuelve a entrar toma el dueño del documento.</summary>
    internal void Reenter(Guid ownerId) => OwnerId = ownerId;
}
