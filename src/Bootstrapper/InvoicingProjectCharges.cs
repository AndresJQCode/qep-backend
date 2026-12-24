using Modules.Invoicing.Application;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IInvoicingProjectCharges"/> (spec 2026-12-23, tarjeta 676): sólo traduce, y entrega la foto completa con que se
/// arma la factura (tarjeta 731). Lo que frena el cobro lo dicen
/// Proyectos y, sólo en uno confirmado, lo que le falta al cliente, Cotizaciones; uno que no está confirmado no le falta un dato: no es el
/// momento.
/// </summary>
internal sealed class InvoicingProjectCharges(ProjectChargeInvoiceSource source) : IInvoicingProjectCharges
{
    public async Task<InvoicingProjectCharge> GetAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var (facts, external) = await source.GetAsync(tenantId, projectId, chargeId, cancellationToken);
        IEnumerable<string> codes = facts.IsConfirmed ? [.. facts.Blockers, .. external.Missing] : facts.Blockers;
        return new InvoicingProjectCharge(
            facts.ProjectId,
            facts.ChargeId,
            facts.Version,
            facts.Currency,
            facts.Today,
            facts.CompanyId,
            facts.Amounts.Base,
            facts.Amounts.TaxAmount,
            facts.Amounts.Total,
            facts.CanBePrepared,
            facts.IsConfirmed,
            facts.Blockers,
            [.. codes.Select(code => new InvoiceMissing(code, null, null))],
            [.. facts.Lines.Select(line => new InvoicingChargeLine(
                line.Service.VariantId, $"{facts.Concept} ({line.Service.Name})", line.Base, line.Service.TaxPercentage, line.TaxAmount))],
            [.. external.Withholdings.Select(value => new InvoicingChargeWithholding(
                value.TaxRateId, value.Name, value.Type, value.Percentage, value.Amount))],
            facts.Account?.BankName,
            facts.Account?.AccountNumber,
            InvoicingBilledParties.Of(external.BilledParty),
            facts.ResponsibleMemberId,
            facts.ResponsibleName,
            facts.Observations);
    }
}
