using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

public interface IInboundDocumentRepository
{
    void Add(InboundDocument document);

    /// <summary>Rastreado, con líneas.</summary>
    Task<InboundDocument?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>El documento abierto de una orden (en cualquier bodega del tenant), rastreado y con líneas.</summary>
    Task<InboundDocument?> FindOpenBySourceAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Cuántos documentos de entrada abiertos tiene el tenant, en cualquier bodega: apagar la recepción se frena mientras haya
    /// alguno (spec T3a §5.1 y T4 §5.7). Sin rastreo.</summary>
    Task<int> CountOpenAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<bool> HasClosedForSourceAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Id de la orden a id de su documento abierto, sólo para las órdenes que lo tienen.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> FindOpenIdsBySourceAsync(
        Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken);

    /// <summary>Las órdenes de la lista cuyo documento ya está cerrado.</summary>
    Task<IReadOnlySet<Guid>> FindClosedSourcesAsync(Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken);

    /// <summary>El estado del documento, sin rastreo y sin cargar líneas: la ficha de una novedad de recepción lo necesita para saber si
    /// todavía puede aceptarse en el stock. <c>null</c> si no existe en el tenant.</summary>
    Task<InboundDocumentStatus?> FindStatusAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Sin rastreo, con líneas; del más reciente al más antiguo (<c>opened_at DESC, id DESC</c>).</summary>
    Task<(IReadOnlyList<InboundDocument> Items, int Total)> ListAsync(
        Guid tenantId, InboundDocumentStatus? status, Guid? warehouseId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Lo que falta por recibir de documentos abiertos: <c>SUM(GREATEST(0, expected_qty - received_qty))</c> (spec T3a §10b.12).</summary>
    Task<decimal> SumExpectedAsync(Guid tenantId, Guid? warehouseId, Guid? ownerId, Guid? variantId, CancellationToken cancellationToken);
}
