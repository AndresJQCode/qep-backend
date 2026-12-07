using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

public sealed record ListEquipmentTypesQuery(Guid TenantId) : IQuery<EquipmentTypesDto>;

/// <summary>El catálogo del tenant. Siembra los seis tipos de nacimiento la primera vez (P-8, «un GET que escribe»): el gancho de
/// activación puede fallar, la semilla de desarrollo no pasa por él y un tenant que ya tenía <c>wms</c> nunca lo recibe.</summary>
public sealed class ListEquipmentTypesHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IEquipmentTypeSeeds seeds,
    IEquipmentTypeRepository types)
    : IQueryHandler<ListEquipmentTypesQuery, EquipmentTypesDto>
{
    public async Task<EquipmentTypesDto> HandleAsync(ListEquipmentTypesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await seeds.EnsureAsync(query.TenantId, cancellationToken);

        var usages = await types.ListAsync(query.TenantId, cancellationToken);

        return new EquipmentTypesDto([.. usages.Select(usage => EquipmentRules.ToDto(usage.Type, usage.InUse))]);
    }
}
