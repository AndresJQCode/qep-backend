using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record GetAdjustmentQuery(Guid TenantId, Guid AdjustmentId) : IQuery<AdjustmentDto>;

/// <summary>La ficha de un ajuste (BFF): el mismo <see cref="AdjustmentDto"/> de la lista, para que el enlace de una novedad abra el
/// ajuste y no el listado entero. Mismo permiso que la lista (<c>DocumentRead</c> con el tenant); un id inexistente o de otro tenant es
/// 404 <c>wms.adjustment.not_found</c>, con el criterio de la ficha de una novedad: se busca con el tenant del llamador.</summary>
public sealed class GetAdjustmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IAdjustmentRepository adjustments,
    AdjustmentDtoComposer composer)
    : IQueryHandler<GetAdjustmentQuery, AdjustmentDto>
{
    public async Task<AdjustmentDto> HandleAsync(GetAdjustmentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        var adjustment = await adjustments.GetAsync(query.TenantId, query.AdjustmentId, cancellationToken)
            ?? throw WmsNotFound.Adjustment(query.AdjustmentId);
        await authorization.EnsureAsync(
            executionContext,
            query.TenantId,
            WmsPermissions.DocumentRead,
            adjustment.OwnerId.Value,
            adjustment.WarehouseId.Value,
            cancellationToken);
        return await composer.ComposeAsync(adjustment, null, cancellationToken);
    }
}
