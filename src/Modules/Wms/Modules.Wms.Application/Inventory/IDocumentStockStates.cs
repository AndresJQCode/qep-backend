using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>La fila por documento del inventario básico (spec §5.2). Rastreada: lo que cambia el aplicador se guarda con el
/// <c>SaveChanges</c> del consumidor, junto con el inbox.</summary>
public interface IDocumentStockStates
{
    Task<DocumentStockState?> FindAsync(Guid tenantId, string documentType, Guid documentId, CancellationToken ct);

    void Add(DocumentStockState state);

    /// <summary>El estado de cada documento (sin rastreo) por id, para los que tienen fila. T5: la lista «por preparar» dice por qué un
    /// pedido no se puede liberar.</summary>
    Task<IReadOnlyDictionary<Guid, DocumentStockStatus>> FindStatusesAsync(
        Guid tenantId, string documentType, IReadOnlyCollection<Guid> documentIds, CancellationToken ct);
}

/// <summary>Lo que el aplicador avisa de lo que aparta o corrige: log y métrica, que Application no conoce.</summary>
public interface IInventoryEventTelemetry
{
    /// <summary>Una línea que no se mueve (§5.6): advertencia y contador por motivo.</summary>
    void LineSkipped(Guid tenantId, string documentType, Guid documentId, Guid lineId, SkipReason reason);

    /// <summary>El <c>occurredAt</c> del evento quedó fuera de la ventana del ledger y se usó la hora del proceso.</summary>
    void OccurredAtOutOfWindow(Guid tenantId, string documentType, Guid documentId, DateTimeOffset occurredAt);

    /// <summary>Una regla <c>Auto</c> no liberó el pedido (spec T5 §5.1): el pedido queda <c>Reserved</c> o <c>Pending</c> y el supervisor lo
    /// resuelve. <paramref name="reason"/> dice por qué.</summary>
    void AutoReleaseSkipped(Guid tenantId, Guid orderId, string source, string reason);
}
