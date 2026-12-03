using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetInventoryEventStopQuery(Guid TenantId, Guid StopId) : IQuery<InventoryEventStopDto>;

/// <summary>El detalle de una detención: documento, evento, intentos, error, líneas y la historia de acciones. La busca con el tenant
/// del llamador: la de otro tenant no llega hasta acá (403, nunca 404).</summary>
public sealed class GetInventoryEventStopHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IInventoryEventStops stops,
    InventoryEventStopComposer composer)
    : IQueryHandler<GetInventoryEventStopQuery, InventoryEventStopDto>
{
    public async Task<InventoryEventStopDto> HandleAsync(GetInventoryEventStopQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.InventoryEventsManage, ct: cancellationToken);

        var stop = await stops.FindAsync(query.TenantId, query.StopId, cancellationToken)
            ?? throw WmsNotFound.InventoryEventStop(query.StopId);
        return await composer.ComposeAsync(stop, cancellationToken);
    }
}
