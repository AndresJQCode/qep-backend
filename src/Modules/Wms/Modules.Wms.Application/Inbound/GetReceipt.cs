using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetReceiptQuery(Guid TenantId, Guid ReceiptId) : IQuery<ReceiptDto>;

/// <summary>La recepción con sus conteos sumados por clave y los deltas de quien pregunta (spec T3a §7, §12 I11). Con la recepción
/// apagada responde 404 (§12 B1). Una recepción <c>Confirmed</c> o <c>Discarded</c> también se lee.</summary>
public sealed class GetReceiptHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    ReceiptComposer composer)
    : IQueryHandler<GetReceiptQuery, ReceiptDto>
{
    public async Task<ReceiptDto> HandleAsync(GetReceiptQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        if (!await gate.IsEnabledAsync(query.TenantId, cancellationToken))
        {
            throw WmsNotFound.Receipt(query.ReceiptId);
        }

        var receipt = await receipts.GetAsync(query.TenantId, query.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(query.ReceiptId);
        var document = await documents.GetAsync(query.TenantId, receipt.InboundDocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(receipt.InboundDocumentId);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, document.OwnerId, document.WarehouseId, cancellationToken);
        return await composer.ComposeAsync(receipt, document, cancellationToken);
    }
}
