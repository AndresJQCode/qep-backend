using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Domain.Control;

/// <summary>Un conteo por RFID de una estantería: quién, qué, cuándo y su resultado. Inmutable: se guarda al enviarlo y no cambia.</summary>
public sealed class RfidCount
{
    private readonly List<RfidCountLine> _lines = [];

    private RfidCount()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public WarehouseId WarehouseId { get; private set; }

    public LocationId RackId { get; private set; }

    /// <summary>La membresía de quien contó.</summary>
    public Guid CountedBy { get; private set; }

    public string DeviceId { get; private set; } = string.Empty;

    /// <summary>La hora del equipo.</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>La hora del servidor.</summary>
    public DateTimeOffset RecordedAt { get; private set; }

    public int UnknownTags { get; private set; }

    public IReadOnlyList<RfidCountLine> Lines => _lines;

    /// <summary>El <paramref name="id"/> lo pone quien cuenta: la auditoría de los ajustes que propone ya lo nombra antes de que
    /// existan las líneas.</summary>
    public static RfidCount Create(
        Guid id,
        Guid tenantId,
        WarehouseId warehouse,
        LocationId rack,
        Guid countedBy,
        string deviceId,
        DateTimeOffset occurredAt,
        DateTimeOffset recordedAt,
        int unknownTags,
        IReadOnlyList<RfidCountLine> lines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentNullException.ThrowIfNull(lines);

        var count = new RfidCount
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouse,
            RackId = rack,
            CountedBy = countedBy,
            DeviceId = deviceId,
            OccurredAt = occurredAt.ToUniversalTime(),
            RecordedAt = recordedAt.ToUniversalTime(),
            UnknownTags = unknownTags,
        };
        count._lines.AddRange(lines);
        return count;
    }
}
