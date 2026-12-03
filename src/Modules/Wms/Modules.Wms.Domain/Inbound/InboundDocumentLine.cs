namespace Modules.Wms.Domain.Inbound;

/// <summary>Una línea del documento de entrada. Sus cantidades las cambia sólo <see cref="InboundDocument"/>.</summary>
public sealed class InboundDocumentLine
{
    private InboundDocumentLine()
    {
    }

    public Guid Id { get; private set; }

    public Guid InboundDocumentId { get; private set; }

    public Guid SourceLineId { get; private set; }

    public Guid? VariantId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public decimal ExpectedQty { get; private set; }

    /// <summary>Sólo lo que entró <c>Received</c>.</summary>
    public decimal ReceivedQty { get; private set; }

    public decimal QuarantinedQty { get; private set; }

    public decimal DamagedQty { get; private set; }

    public int Position { get; private set; }

    /// <summary>Lo que falta por recibir: la cuarentena no cuenta como recibido (spec T3a §6.3).</summary>
    public decimal Remaining => Math.Max(0, ExpectedQty - ReceivedQty);

    /// <summary>Lo que faltó al cerrar: lo dañado cuenta como llegado (spec §12 Q1).</summary>
    public decimal ShortfallQty => Math.Max(0, ExpectedQty - ReceivedQty - DamagedQty);

    internal static InboundDocumentLine Create(Guid inboundDocumentId, InboundLineSnapshot snapshot, int position) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            InboundDocumentId = inboundDocumentId,
            SourceLineId = snapshot.SourceLineId,
            VariantId = snapshot.VariantId,
            Code = snapshot.Code,
            Name = snapshot.Name,
            ExpectedQty = snapshot.ExpectedQty,
            Position = position,
        };

    internal void AssignVariant(Guid variantId) => VariantId = variantId;

    internal void Adjust(decimal received = 0m, decimal quarantined = 0m, decimal damaged = 0m)
    {
        var newReceived = ReceivedQty + received;
        var newQuarantined = QuarantinedQty + quarantined;
        var newDamaged = DamagedQty + damaged;
        if (newReceived < 0 || newQuarantined < 0 || newDamaged < 0)
        {
            throw new InvalidOperationException("A line quantity cannot go below zero.");
        }

        ReceivedQty = newReceived;
        QuarantinedQty = newQuarantined;
        DamagedQty = newDamaged;
    }
}
