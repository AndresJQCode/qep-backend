namespace Modules.Wms.Domain.Inbound;

/// <summary>La clave sobre la que se suman los deltas: variante, línea de la orden (nula si no está en ella), lote, vencimiento y
/// condición. <c>LotUnknown</c> aparte de un lote nulo: «No sé el lote» no es una variante sin lote (spec §12 B3). T3b §5.2 suma la
/// placa: deshacer «3 en el palet P1» no puede restar lo contado suelto; <c>null</c> es suelto.</summary>
public sealed record ReceiptCountKey(
    Guid VariantId,
    Guid? SourceLineId,
    string? LotCode,
    DateOnly? ExpiresOn,
    ReceiptCondition Condition,
    bool LotUnknown,
    Guid? HandlingUnitId = null);

/// <summary>Lo que el operario manda en un escaneo o una cantidad tecleada.</summary>
public sealed record ReceiptCountInput(
    Guid VariantId,
    Guid? SourceLineId,
    decimal Delta,
    string? LotCode,
    DateOnly? ExpiresOn,
    ReceiptCondition Condition,
    bool LotUnknown,
    IReadOnlyList<Guid> PhotoFileIds,
    string? RawCode,
    string? DeviceId,
    DateTimeOffset CountedAt,
    Guid? HandlingUnitId = null,
    string? Serial = null);

/// <summary>Lo que recibe el reparto de <see cref="ReceiptAllocator"/>: un conteo guardado, o uno que viaja en una novedad
/// (<c>LateCount</c>, <c>LotMissing</c>) y por eso no tiene <c>CountId</c>.</summary>
public sealed record CountedQuantity(
    Guid? CountId,
    Guid CountedBy,
    ReceiptCountKey Key,
    decimal Delta,
    IReadOnlyList<Guid> PhotoFileIds,
    string? Serial = null);

/// <summary>
/// Un delta contado (spec T3a §5.3). Sólo se inserta: no hay camino de actualización. <c>CountedAt</c> es la hora del celular, tal
/// cual y en UTC, sin acotarla a la ventana del ledger (el asiento usa la hora de <c>confirm</c>, spec §12 I6).
/// </summary>
public sealed class ReceiptCount
{
    /// <summary>Las fotos de un conteo dañado; es el tope de evidencia de una novedad, que <c>Inbound</c> no puede leer de <c>Control</c>.</summary>
    public const int MaxPhotos = 5;

    // Un puñado de ids sin identidad que viaja entero con la fila (como `DocumentStockState.SkippedLineIds`).
    private List<Guid> _photoFileIds = [];

    private ReceiptCount()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ReceiptId { get; private set; }

    public Guid VariantId { get; private set; }

    public Guid? SourceLineId { get; private set; }

    public string? LotCode { get; private set; }

    public DateOnly? ExpiresOn { get; private set; }

    public ReceiptCondition Condition { get; private set; }

    public bool LotUnknown { get; private set; }

    public decimal Delta { get; private set; }

    /// <summary>T3b §5.2: la placa de esta recepción dentro de la cual se contó; <c>null</c> es suelto.</summary>
    public Guid? HandlingUnitId { get; private set; }

    /// <summary>T3b §5.4 (spec serie §6.1): la serie contada de una variante por serie, con delta <c>+1</c> o <c>-1</c>; <c>null</c> en
    /// las demás. No está en la clave: las series netas de una clave salen de sumar sus conteos.</summary>
    public string? Serial { get; private set; }

    public string? RawCode { get; private set; }

    public IReadOnlyList<Guid> PhotoFileIds => _photoFileIds;

    public Guid CountedBy { get; private set; }

    public string? DeviceId { get; private set; }

    public DateTimeOffset CountedAt { get; private set; }

    public string OperationKey { get; private set; } = string.Empty;

    public ReceiptCountKey Key => new(VariantId, SourceLineId, LotCode, ExpiresOn, Condition, LotUnknown, HandlingUnitId);

    public static ReceiptCount Record(Guid tenantId, Guid receiptId, ReceiptCountInput input, Guid countedBy, string operationKey)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey);
        if (input.Delta == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input), input.Delta, "A count delta cannot be zero.");
        }

        var photos = input.PhotoFileIds ?? [];
        if (photos.Count > MaxPhotos || (photos.Count > 0 && input.Condition != ReceiptCondition.Damaged))
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentEvidenceInvalid,
                $"Las fotos sólo acompañan a un conteo dañado y son a lo sumo {MaxPhotos}.");
        }

        return new ReceiptCount
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ReceiptId = receiptId,
            VariantId = input.VariantId,
            SourceLineId = input.SourceLineId,
            LotCode = string.IsNullOrWhiteSpace(input.LotCode) ? null : input.LotCode.Trim(),
            ExpiresOn = input.ExpiresOn,
            Condition = input.Condition,
            LotUnknown = input.LotUnknown,
            Delta = input.Delta,
            HandlingUnitId = input.HandlingUnitId,
            Serial = string.IsNullOrWhiteSpace(input.Serial) ? null : input.Serial.Trim(),
            RawCode = string.IsNullOrWhiteSpace(input.RawCode) ? null : input.RawCode.Trim(),
            _photoFileIds = [.. photos],
            CountedBy = countedBy,
            DeviceId = string.IsNullOrWhiteSpace(input.DeviceId) ? null : input.DeviceId.Trim(),
            CountedAt = input.CountedAt.ToUniversalTime(),
            OperationKey = operationKey,
        };
    }

    public CountedQuantity ToCounted() => new(Id, CountedBy, Key, Delta, PhotoFileIds, Serial);
}
