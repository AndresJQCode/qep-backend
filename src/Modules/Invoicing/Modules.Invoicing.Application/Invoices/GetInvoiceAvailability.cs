using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Si el pedido se puede facturar ya y con qué (<c>invoicing.invoice.issue</c>).</summary>
public sealed record GetInvoiceAvailabilityQuery(Guid TenantId, Guid OrderId) : IQuery<InvoiceAvailabilityDto>;

/// <summary>
/// <c>available</c> dice si se puede facturar <b>ahora</b>; si no, <c>reason</c> es el código (<c>invoicing.invoice.no_company</c>,
/// <c>invoicing.invoice.no_connection</c>, <c>invoicing.invoice.currency_unsupported</c> o <c>invoicing.connection_unavailable</c>) y es
/// <c>null</c> cuando sí. BFF: <c>queuedBatchId</c> es la tanda sin terminar que tiene el pedido, para que la pantalla retome el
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
/// tanda no discrepen. No escribe, no arma la factura, no toma el candado y no llama al proveedor. Lo que no es de la conexión (pedido sin
/// pagar, datos del cliente…) sigue siendo el 422 de las precondiciones del pedido.
/// </summary>
public sealed class GetInvoiceAvailabilityHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoicingOrders orders,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceBatchRepository batches) : IQueryHandler<GetInvoiceAvailabilityQuery, InvoiceAvailabilityDto>
{
    public async Task<InvoiceAvailabilityDto> HandleAsync(GetInvoiceAvailabilityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, query.TenantId, cancellationToken);

        var queuedBatchId = await batches.FindOpenBatchIdAsync(query.TenantId, query.OrderId, cancellationToken);
        var order = await orders.FindForInvoicingAsync(query.TenantId, query.OrderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{query.OrderId}' was not found.");
        if (order.CompanyId is not { } companyId)
        {
            return new(false, InvoicingErrorCodes.InvoiceNoCompany, queuedBatchId, null, null);
        }

        var companyName = (await companies.FindAsync(query.TenantId, companyId, cancellationToken))?.Name;
        var assignment = await assignments.FindAsync(query.TenantId, companyId, cancellationToken);
        if (assignment is not { ProviderKey: { } providerKey, ConnectionId: { } connectionId })
        {
            return new(false, InvoicingErrorCodes.InvoiceNoConnection, queuedBatchId, companyName, null);
        }

        var reference = InvoiceSupport.ProviderRefOf(providers, providerKey);
        var reason = await ReasonAsync(query.TenantId, providerKey, connectionId, order.Currency, cancellationToken);
        return new(reason is null, reason, queuedBatchId, companyName, reference);
    }

    // Por qué ese proveedor no puede facturar con esa conexión; null si puede.
    private async Task<string?> ReasonAsync(
        Guid tenantId, string providerKey, Guid connectionId, string currency, CancellationToken cancellationToken)
    {
        var provider = providers.FirstOrDefault(value => string.Equals(value.Key, providerKey, StringComparison.Ordinal));
        if (provider is null)
        {
            return InvoicingErrorCodes.ConnectionUnavailable;
        }

        switch (await provider.RefusalForAsync(tenantId, connectionId, currency, cancellationToken))
        {
            case InvoicePreparationRefusal.CurrencyUnsupported:
                return InvoicingErrorCodes.InvoiceCurrencyUnsupported;
            case InvoicePreparationRefusal.NotConfigured:
                return InvoicingErrorCodes.InvoiceNoConnection;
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
