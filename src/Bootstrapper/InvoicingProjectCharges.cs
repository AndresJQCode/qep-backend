using Modules.Invoicing.Application;
using Modules.Projects.Application;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="IInvoicingProjectCharges"/> (spec 2026-12-23, tarjeta 676): sólo traduce, y entrega la foto completa con que se
/// arma la factura (tarjeta 731). Lo que frena el cobro lo dicen
/// Proyectos y, sólo en uno confirmado, lo que le falta al cliente, Cotizaciones; uno que no está confirmado no le falta un dato: no es el
/// momento.
/// </summary>
internal sealed class InvoicingProjectCharges(ProjectChargeInvoiceSource source, IProjectChargeElectronicInvoicing charges)
    : IInvoicingProjectCharges
{
    public Task EnsureAccessAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        charges.EnsureAccessAsync(KeyOf(tenantId, projectId, chargeId), cancellationToken);

    public Task<long> GetVersionAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        charges.GetVersionAsync(KeyOf(tenantId, projectId, chargeId), cancellationToken);

    public Task<bool> IsMarkedInvoicedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        charges.IsMarkedAsync(KeyOf(tenantId, projectId, chargeId), number, cancellationToken);

    public Task EnsureCanReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        charges.EnsureCanReleaseInvoiceAsync(KeyOf(tenantId, projectId, chargeId), number, cancellationToken);

    public Task MarkInvoicedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken) =>
        charges.MarkInvoicedAsync(KeyOf(tenantId, projectId, chargeId), number, issuedAt, cancellationToken);

    public Task ReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        charges.ReleaseInvoiceAsync(KeyOf(tenantId, projectId, chargeId), number, cancellationToken);

    public async Task<InvoicingProjectCharge> GetAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        var (facts, external) = await source.GetAsync(KeyOf(tenantId, projectId, chargeId), cancellationToken);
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

    private static ProjectChargeKey KeyOf(Guid tenantId, Guid projectId, Guid chargeId) => new(tenantId, projectId, chargeId);
}
