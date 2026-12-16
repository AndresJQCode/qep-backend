using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.CallFailures;

/// <summary><c>GET …/siigo/call-failures/{id}</c> (<c>siigo.calls.read</c>).</summary>
public sealed record GetSiigoCallFailureQuery(Guid TenantId, Guid Id) : IQuery<SiigoCallFailureDetailDto>;

/// <summary>
/// La fachada de la ruta vieja (spec 2026-12-16): tenant, permiso y módulo de Siigo primero (403, nunca 404); el detalle lo lee Facturación
/// electrónica, y un id que no es del tenant, de otro Proveedor de facturación o vencido es 404 <c>siigo.call_failure.not_found</c>.
/// </summary>
public sealed class GetSiigoCallFailureHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing) : IQueryHandler<GetSiigoCallFailureQuery, SiigoCallFailureDetailDto>
{
    public async Task<SiigoCallFailureDetailDto> HandleAsync(GetSiigoCallFailureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, SiigoPermissions.CallsRead, cancellationToken);
        return await invoicing.GetCallFailureAsync(query.TenantId, query.Id, cancellationToken);
    }
}
