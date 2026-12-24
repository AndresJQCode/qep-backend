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
    public Task EnsureAccessAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        charges.EnsureAccessAsync(KeyOf(key), cancellationToken);

    public Task<long> GetVersionAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        charges.GetVersionAsync(KeyOf(key), cancellationToken);

    public Task<bool> IsConfirmedAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        charges.IsConfirmedAsync(KeyOf(key), cancellationToken);

    public Task<bool> IsMarkedInvoicedAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        charges.IsMarkedAsync(KeyOf(key), number, cancellationToken);

    public Task EnsureCanReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        charges.EnsureCanReleaseInvoiceAsync(KeyOf(key), number, cancellationToken);

    public Task MarkInvoicedAsync(
        InvoicingProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken) =>
        charges.MarkInvoicedAsync(KeyOf(key), number, issuedAt, cancellationToken);

    public Task ReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        charges.ReleaseInvoiceAsync(KeyOf(key), number, cancellationToken);

    public async Task<InvoicingProjectCharge> GetAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken)
    {
        var (facts, external) = await source.GetAsync(KeyOf(key), cancellationToken);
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

    private static ProjectChargeKey KeyOf(InvoicingProjectChargeKey key) => new(key.TenantId, key.ProjectId, key.ChargeId);
}
