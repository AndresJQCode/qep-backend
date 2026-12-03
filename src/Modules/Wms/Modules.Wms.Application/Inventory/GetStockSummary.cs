using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetStockSummaryQuery(Guid TenantId, Guid? WarehouseId, Guid? OwnerId, Guid? VariantId) : IQuery<StockSummaryDto>;

/// <summary>El resumen de existencias (RF-021). Todo sale de <c>wms.v_stock_summary</c>; <c>Expected</c> se compone acá desde los
/// documentos de entrada abiertos (RF-026, spec T3a §10b.12): lo que todavía falta recibir, por bodega, dueño y variante.</summary>
public sealed class GetStockSummaryHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IStockReadQueries queries,
    IInboundDocumentRepository inboundDocuments,
    ReceivingGate receivingGate,
    IWarehouseRepository warehouses)
    : IQueryHandler<GetStockSummaryQuery, StockSummaryDto>
{
    public async Task<StockSummaryDto> HandleAsync(GetStockSummaryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.StockRead, query.OwnerId, query.WarehouseId, cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var row = await queries.SummarizeAsync(query.TenantId, query.WarehouseId, query.OwnerId, query.VariantId, cancellationToken);

        // Con la recepción apagada (spec T3a 12 B1) los documentos abiertos que hayan quedado no prometen nada: no se puede recibir contra
        // ellos, así que lo esperado es 0 y la pantalla no muestra un faltante que nadie puede contar.
        var expected = await receivingGate.IsEnabledAsync(query.TenantId, cancellationToken)
            ? await inboundDocuments.SumExpectedAsync(query.TenantId, query.WarehouseId, query.OwnerId, query.VariantId, cancellationToken)
            : 0m;

        return new StockSummaryDto(
            row.OnHand, row.Received, row.Available, row.Pickable, row.Reserved, row.Blocked, row.InTransit, expected);
    }
}
