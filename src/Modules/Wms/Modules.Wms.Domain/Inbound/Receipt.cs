namespace Modules.Wms.Domain.Inbound;

/// <summary>
/// La sesión de conteo de un documento de entrada (spec T3a §5.3). A lo sumo una <c>Counting</c> por documento. Contar no sube la
/// versión (spec §12 I7: cada escaneo dejaría en 412 la pantalla del supervisor); sólo <see cref="Confirm"/> y <see cref="Discard"/>.
/// </summary>
public sealed class Receipt
{
    private Receipt()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid InboundDocumentId { get; private set; }

    public ReceiptStatus Status { get; private set; }

    public Guid StartedBy { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public long Version { get; private set; }

    public static Receipt Start(Guid tenantId, Guid inboundDocumentId, Guid startedBy, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            InboundDocumentId = inboundDocumentId,
            Status = ReceiptStatus.Counting,
            StartedBy = startedBy,
            StartedAt = now.ToUniversalTime(),
            Version = 1,
        };

    public void Confirm(Guid by, DateTimeOffset now)
    {
        EnsureCounting();
        Status = ReceiptStatus.Confirmed;
        ConfirmedBy = by;
        ConfirmedAt = now.ToUniversalTime();
        Version++;
    }

    public void Discard(DateTimeOffset now)
    {
        EnsureCounting();
        Status = ReceiptStatus.Discarded;
        Version++;
    }

    public void EnsureCounting()
    {
        if (Status != ReceiptStatus.Counting)
        {
            throw new WmsDomainException(WmsErrorCodes.ReceiptNotCounting, "La recepción ya no está en conteo.");
        }
    }
}
