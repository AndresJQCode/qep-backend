using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record ListReceivableOrdersQuery(Guid TenantId, string? Search, int Page, int PageSize) : IQuery<ReceivableOrderPageDto>;

/// <summary>
/// Las órdenes que se pueden recibir (spec T3a §7, §10b.11). Con la recepción apagada la lista sale vacía (§12 B1). Una orden que sigue
/// <c>Confirmed</c> pero ya tiene su documento <c>Closed</c> (el consumidor de Compras va atrasado o falla) se quita de la página, igual
/// que una sin líneas recibibles: por eso la página puede traer menos filas que <c>PageSize</c>, y <c>TotalCount</c> las cuenta.
/// </summary>
public sealed class ListReceivableOrdersHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    IWmsPurchaseOrderReader orders,
    IInboundDocumentRepository documents)
    : IQueryHandler<ListReceivableOrdersQuery, ReceivableOrderPageDto>
{
    public async Task<ReceivableOrderPageDto> HandleAsync(ListReceivableOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        if (!await gate.IsEnabledAsync(query.TenantId, cancellationToken))
        {
            return new ReceivableOrderPageDto([], page, pageSize, 0, ReceivingEnabled: false);
        }

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var (items, total) = await orders.ListReceivableAsync(query.TenantId, search, page, pageSize, cancellationToken);
        var ids = items.Select(item => item.Id).ToList();
        var open = await documents.FindOpenIdsBySourceAsync(query.TenantId, ids, cancellationToken);
        var closed = await documents.FindClosedSourcesAsync(query.TenantId, ids, cancellationToken);
        return new ReceivableOrderPageDto(
            [.. items
                .Where(item => item.LineCount > 0 && !closed.Contains(item.Id))
                .Select(item => new ReceivableOrderDto(
                    item.Id, item.Number, item.SupplierName, item.ConfirmedAt, item.LineCount, open.TryGetValue(item.Id, out var documentId) ? documentId : null))],
            page,
            pageSize,
            total,
            ReceivingEnabled: true);
    }
}
