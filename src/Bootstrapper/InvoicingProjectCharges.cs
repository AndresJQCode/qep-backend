using Modules.Invoicing.Application;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IInvoicingProjectCharges"/> (spec 2026-12-23, tarjeta 676): sólo traduce. Lo que frena el cobro lo dicen
/// Proyectos y, sólo en uno confirmado, lo que le falta al cliente, Cotizaciones; uno que no está confirmado no le falta un dato: no es el
/// momento.
/// </summary>
internal sealed class InvoicingProjectCharges(ProjectChargeInvoiceSource source) : IInvoicingProjectCharges
{
    public async Task<InvoicingProjectChargeRef> GetAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var (facts, external) = await source.GetAsync(tenantId, projectId, chargeId, cancellationToken);
        IEnumerable<string> codes = facts.IsConfirmed ? [.. facts.Blockers, .. external.Missing] : facts.Blockers;
        return new InvoicingProjectChargeRef(
            facts.ChargeId,
            facts.Currency,
            facts.CompanyId,
            facts.Amounts.Base,
            facts.Amounts.TaxAmount,
            facts.Amounts.Total,
            facts.CanBePrepared,
            facts.IsConfirmed,
            [.. codes.Select(code => new InvoiceMissing(code, null, null))]);
    }
}
