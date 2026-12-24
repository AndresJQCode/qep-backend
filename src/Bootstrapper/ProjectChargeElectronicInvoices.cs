using Modules.Invoicing.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper;

/// <summary>
/// Le dice a Projects qué cobros tienen una factura electrónica vigente (tarjeta 677) y cuáles quedaron anuladas (tarjeta 753). Con Facturación electrónica apagada (ni ella ni sus
/// alias) no hay ninguna: la empresa no tendría cómo resolverla, así que no la puede frenar. Calco de <c>InvoicingOpenInvoiceCheck</c>.
/// </summary>
internal sealed class ProjectChargeElectronicInvoices(
    IInvoiceRepository invoices, ITenantModules tenantModules, InvoicingAccess access) : IProjectChargeElectronicInvoices
{
    public async Task<IReadOnlySet<Guid>> ListLiveAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken)
    {
        if (!await IsEnabledAsync(tenantId, cancellationToken))
        {
            return new HashSet<Guid>();
        }

        return (await invoices.ListLiveProjectChargeIdsAsync(tenantId, chargeIds, cancellationToken)).ToHashSet();
    }

    public async Task<IReadOnlySet<string>> ListAnnulledNumbersAsync(
        Guid tenantId, Guid chargeId, CancellationToken cancellationToken)
    {
        if (!await IsEnabledAsync(tenantId, cancellationToken)
            || (await invoices.ListLiveProjectChargeIdsAsync(tenantId, [chargeId], cancellationToken)).Count > 0)
        {
            return new HashSet<string>();
        }

        return (await invoices.ListAnnulledProjectChargeNumbersAsync(tenantId, chargeId, cancellationToken)).ToHashSet();
    }

    private async Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        return modules is null || access.AcceptedModules.Any(modules.IsEnabled);
    }
}
