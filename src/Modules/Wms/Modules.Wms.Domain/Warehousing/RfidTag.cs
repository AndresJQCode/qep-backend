namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Una etiqueta RFID y la variante a la que está asociada (una etiqueta por bulto). Sólo guarda la asociación vigente: la historia
/// vive en la auditoría. No mueve stock. El EPC es único por tenant; el índice lo frena y <c>WmsUnitOfWork</c> lo traduce.
/// </summary>
public sealed class RfidTag
{
    private RfidTag()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Epc { get; private set; } = string.Empty;

    public Guid VariantId { get; private set; }

    /// <summary>La membresía de quien la dejó en su variante actual.</summary>
    public Guid AssignedBy { get; private set; }

    public DateTimeOffset AssignedAt { get; private set; }

    public static RfidTag Create(Guid id, Guid tenantId, string epc, Guid variantId, Guid assignedBy, DateTimeOffset now) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            Epc = RfidEpc.Normalize(epc),
            VariantId = variantId,
            AssignedBy = assignedBy,
            AssignedAt = now,
        };

    public void ReassignTo(Guid variantId, Guid assignedBy, DateTimeOffset now)
    {
        VariantId = variantId;
        AssignedBy = assignedBy;
        AssignedAt = now;
    }
}
