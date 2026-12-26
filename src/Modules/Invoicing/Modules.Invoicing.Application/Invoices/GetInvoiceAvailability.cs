using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Si el pedido se puede facturar ya y con qué (<c>invoicing.invoice.issue</c>).</summary>
public sealed record GetInvoiceAvailabilityQuery(Guid TenantId, Guid OrderId) : IQuery<InvoiceAvailabilityDto>;

/// <summary>
/// <c>available</c> dice si se puede facturar <b>ahora</b>; si no, <c>reason</c> es el código y es <c>null</c> cuando sí. El código es el de
/// la precondición del pedido sin cumplir (<c>order.*</c>, el mismo 422 de la vista previa y la tanda) o, si el pedido las cumple,
/// <c>invoicing.invoice.no_company</c>, <c>invoicing.invoice.no_connection</c>, <c>invoicing.invoice.currency_unsupported</c> o
/// <c>invoicing.connection_unavailable</c>. BFF: <c>queuedBatchId</c> es la tanda sin terminar que tiene el pedido, para que la pantalla retome el
/// seguimiento al recargar; <c>companyName</c> y <c>provider</c> van porque la pantalla dice «La empresa X no tiene proveedor» o «Facturar con
/// Y» sin pedir la lista de empresas ni la asignación (quien factura no tiene permiso de configuración). <c>provider</c> nulo es «sin
/// proveedor», no un error.
/// </summary>
public sealed record InvoiceAvailabilityDto(
    bool Available,
    string? Reason,
    Guid? QueuedBatchId,
    string? CompanyName,
    InvoicingProviderRefDto? Provider);

/// <summary>
/// Resuelve en el orden de la emisión (pedido → empresa → proveedor → lo que el proveedor rechaza → conexión), para que la pantalla y la
/// tanda no discrepen. No escribe, no arma la factura, no toma el candado y no llama al proveedor. Una precondición del pedido (sin pagar,
/// datos del cliente…) es el motivo y no un error: la empresa, el proveedor y la tanda viajan igual.
/// </summary>
public sealed class GetInvoiceAvailabilityHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IInvoicingOrders orders,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceBatchRepository batches) : IQueryHandler<GetInvoiceAvailabilityQuery, InvoiceAvailabilityDto>
{
    public async Task<InvoiceAvailabilityDto> HandleAsync(GetInvoiceAvailabilityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, query.TenantId, cancellationToken);

        var queuedBatchId = await batches.FindOpenBatchIdAsync(query.TenantId, query.OrderId, cancellationToken);
        var state = await InvoiceSupport.FindOrderStateAsync(orders, query.TenantId, query.OrderId, cancellationToken);
        var target = await InvoiceSupport.ResolveTargetAsync(assignments, query.TenantId, state.Order, cancellationToken);
        var companyName = target.Order.CompanyId is { } companyId
            ? (await companies.FindAsync(query.TenantId, companyId, cancellationToken))?.Name
            : null;
        if (target is not InvoiceTarget.Resolved resolved)
        {
            return new(false, state.UnmetCode ?? ((InvoiceTarget.Unresolved)target).Reason.Code, queuedBatchId, companyName, null);
        }

        var reference = InvoiceSupport.ProviderRefOf(providers, resolved.ProviderKey);
        // Con una precondición del pedido sin cumplir no se pregunta al proveedor: no cambiaría la respuesta.
        var reason = state.UnmetCode ?? await ReasonAsync(
            query.TenantId, resolved.ProviderKey, resolved.ConnectionId, resolved.Order.Currency, cancellationToken);
        return new(reason is null, reason, queuedBatchId, companyName, reference);
    }

    // Por qué ese proveedor no puede facturar con esa conexión; null si puede.
    private async Task<string?> ReasonAsync(
        Guid tenantId, string providerKey, Guid connectionId, string currency, CancellationToken cancellationToken)
    {
        var provider = InvoiceSupport.FindProvider(providers, providerKey);
        if (provider is null)
        {
            return InvoicingErrorCodes.ConnectionUnavailable;
        }

        if (await provider.RefusalForAsync(tenantId, connectionId, currency, cancellationToken) is { } refusal)
        {
            return InvoiceSupport.RefusedBy(refusal).Code;
        }

        try
        {
            await provider.EnsureConnectionUsableAsync(tenantId, connectionId, cancellationToken);
            return null;
        }
        catch (InvoicingConnectionUnavailableException exception)
        {
            return exception.Code;
        }
    }
}
