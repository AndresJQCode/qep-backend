using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetInboundDocumentQuery(Guid TenantId, Guid DocumentId) : IQuery<InboundDocumentDto>;

/// <summary>La ficha del documento de entrada. Tenant y permiso antes de leer; el documento se busca con el tenant del llamador (otro
/// tenant no llega hasta aquí: 403, nunca 404). Con la recepción apagada responde 404 (spec T3a §12 B1).</summary>
public sealed class GetInboundDocumentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    IInboundDocumentRepository documents,
    InboundDocumentComposer composer)
    : IQueryHandler<GetInboundDocumentQuery, InboundDocumentDto>
{
    public async Task<InboundDocumentDto> HandleAsync(GetInboundDocumentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        if (!await gate.IsEnabledAsync(query.TenantId, cancellationToken))
        {
            throw WmsNotFound.InboundDocument(query.DocumentId);
        }

        var document = await documents.GetAsync(query.TenantId, query.DocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(query.DocumentId);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, document.OwnerId, document.WarehouseId, cancellationToken);
        return await composer.ComposeAsync(document, cancellationToken);
    }
}
