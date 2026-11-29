namespace Modules.Wms.Domain.Inventory;

/// <summary>
/// La fila por documento del inventario básico (spec §5.2): el estado de su máquina, la última versión vista y lo necesario para
/// deshacer exactamente lo que se asentó (bodega, ubicación, lote del asiento y su <c>occurred_at</c>, porque los movimientos están
/// particionados por mes). Todo evento visto la escribe o la actualiza, aunque no tenga efecto: así un cancelado que llegó antes que
/// su creado deja <see cref="LastVersion"/> y el creado viejo no reserva.
/// </summary>
public sealed class DocumentStockState
{
    private readonly List<Guid> _skippedLineIds = [];

    private DocumentStockState()
    {
    }

    public Guid TenantId { get; private set; }

    /// <summary>Uno de <see cref="InventoryDocumentTypes"/>.</summary>
    public string DocumentType { get; private set; } = string.Empty;

    public Guid DocumentId { get; private set; }

    public long LastVersion { get; private set; }

    public DocumentStockStatus Status { get; private set; }

    public Guid? WarehouseId { get; private set; }

    public Guid? LocationId { get; private set; }

    /// <summary>El lote del asiento que dejó el documento: la compensación revierte exactamente sus movimientos.</summary>
    public Guid? PostingBatchId { get; private set; }

    public DateTimeOffset? PostingOccurredAt { get; private set; }

    /// <summary>Las líneas que se apartaron antes del ledger (§5.6): una compensación o una reserva nueva tampoco las toca.</summary>
    public IReadOnlyList<Guid> SkippedLineIds => _skippedLineIds;

    public DateTimeOffset UpdatedAt { get; private set; }

    public static DocumentStockState Create(Guid tenantId, string documentType, Guid documentId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);

        return new DocumentStockState
        {
            TenantId = tenantId,
            DocumentType = documentType,
            DocumentId = documentId,
            LastVersion = 0,
            Status = DocumentStockStatus.None,
            UpdatedAt = now,
        };
    }

    /// <summary>Avanza la versión y el estado. La versión nunca retrocede.</summary>
    public void Advance(long version, DocumentStockStatus status, DateTimeOffset now)
    {
        LastVersion = Math.Max(LastVersion, version);
        Status = status;
        UpdatedAt = now;
    }

    /// <summary>La recepción del WMS tomó la orden (spec T3a §5.6.3): el recibo manual del inventario básico no vuelve a sumar. No toca
    /// <see cref="LastVersion"/>: esa versión es la del último evento de Compras visto. Una orden que el inventario básico ya sumó
    /// (<see cref="DocumentStockStatus.Received"/>) no se marca: quien llama lo comprueba antes y responde <c>wms.inbound.already_received</c>.</summary>
    public void MarkReceivedByWms(DateTimeOffset now)
    {
        if (Status == DocumentStockStatus.Received)
        {
            throw new InvalidOperationException("The basic inventory already received this order; the WMS receipt cannot take it.");
        }

        Status = DocumentStockStatus.ReceivedByWms;
        UpdatedAt = now;
    }

    /// <summary>El pedido pasa al pedido de salida del WMS (spec T5 §5.3): desde acá el consumidor sólo atiende la anulación. Sólo parte de
    /// <see cref="DocumentStockStatus.Reserved"/>; quien llama lo comprueba antes y responde <c>wms.outbound.stock_state_invalid</c>. No toca
    /// <see cref="LastVersion"/>.</summary>
    public void HandToOutbound(DateTimeOffset now)
    {
        if (Status != DocumentStockStatus.Reserved)
        {
            throw new InvalidOperationException($"Only a reserved order can be handed to outbound; this one is {Status}.");
        }

        Status = DocumentStockStatus.HandedToOutbound;
        UpdatedAt = now;
    }

    /// <summary>Anota dónde y cómo quedó el asiento del documento.</summary>
    public void RecordPosting(Guid warehouseId, Guid locationId, Guid? postingBatchId, DateTimeOffset? postingOccurredAt)
    {
        WarehouseId = warehouseId;
        LocationId = locationId;
        PostingBatchId = postingBatchId;
        PostingOccurredAt = postingOccurredAt;
    }

    public void ClearPosting()
    {
        PostingBatchId = null;
        PostingOccurredAt = null;
    }

    public void SetSkippedLines(IEnumerable<Guid> lineIds)
    {
        ArgumentNullException.ThrowIfNull(lineIds);

        var next = lineIds.Distinct().ToList();
        _skippedLineIds.Clear();
        _skippedLineIds.AddRange(next);
    }
}
