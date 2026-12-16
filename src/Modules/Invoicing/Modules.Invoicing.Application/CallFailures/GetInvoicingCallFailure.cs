using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary><c>GET …/invoicing/call-failures/{id}</c> (<c>invoicing.calls.read</c>). <paramref name="Provider"/> no lo llena la ruta: lo
/// llena quien sólo puede ver las fallas de un Proveedor de facturación.</summary>
public sealed record GetInvoicingCallFailureQuery(Guid TenantId, Guid Id, string? Provider = null) : IQuery<InvoicingCallFailureDetailDto>;

/// <summary>
/// Spec 2026-12-16. Tenant, permiso y módulo primero (403, nunca 404); después, un id que no es del tenant (o que ya expiró a los 7 días) es
/// 404 <c>invoicing.call_failure.not_found</c>: el tenant de la ruta ya es el del llamador, así que no confirma nada de otro.
/// </summary>
public sealed class GetInvoicingCallFailureHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoicingCallFailureRepository repository,
    InvoiceDtoReader reader) : IQueryHandler<GetInvoicingCallFailureQuery, InvoicingCallFailureDetailDto>
{
    public async Task<InvoicingCallFailureDetailDto> HandleAsync(
        GetInvoicingCallFailureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoicingAuthorization.EnsureAsync(
            executionContext, tenantModules, access, query.TenantId, InvoicingPermissions.CallsRead, cancellationToken);

        var failure = await repository.FindAsync(query.TenantId, query.Id, query.Provider, cancellationToken)
            ?? throw new ResourceNotFoundException(InvoicingErrorCodes.CallFailureNotFound, "The failed call was not found.");
        return InvoicingCallFailureDetailDto.From(failure, reader);
    }
}
