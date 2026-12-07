using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

public interface IReceiptRepository
{
    void Add(Receipt receipt);

    void AddCount(ReceiptCount count);

    /// <summary>Toma la fila de la recepción con <c>FOR UPDATE</c>, bloqueante (spec T3a §12 B2). Exige la transacción de
    /// <c>BeginTransactionAsync</c>. Devuelve <c>false</c> si la recepción no existe en el tenant.</summary>
    Task<bool> LockAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken);

    /// <summary>El documento de la recepción, sin rastreo y sin bloquear: confirmar y descartar lo necesitan para tomar el candado del
    /// documento <b>antes</b> del de la fila de la recepción. <c>null</c> si la recepción no existe en el tenant.</summary>
    Task<Guid?> FindDocumentIdAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken);

    /// <summary>El número del documento de entrada (<c>InboundDocument.SourceNumber</c>) de cada recepción pedida, sin rastreo y por lote: id de
    /// la recepción → número. Las recepciones que no existen en el tenant no aparecen. Lo usa la composición de tareas para no leer una
    /// recepción y su documento por tarea.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindDocumentNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> receiptIds, CancellationToken cancellationToken);

    /// <summary>Rastreada.</summary>
    Task<Receipt?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>La recepción en conteo del documento, rastreada.</summary>
    Task<Receipt?> FindCountingAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Receipt>> ListByDocumentAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, en orden de servidor (<c>id</c>, UUID v7).</summary>
    Task<IReadOnlyList<ReceiptCount>> ListCountsAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken);

    /// <summary>La suma de deltas de la recepción en conteo por línea de la orden, «lote desconocido» incluido: es el «contado en curso».</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> SumCountingByLineAsync(
        Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken);
}
