using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>Lo que Facturación electrónica ve de un cobro (spec 2026-12-23, tarjeta 676): a uno sin confirmar no se le suma lo que le falta al
/// cliente. Projects y Quotations son dobles de sus contratos.</summary>
public sealed class InvoicingProjectChargesTests
{
    private const string Account = "000-123456";

    private static readonly ExternalProjectInvoicing Incomplete = new(
        new ExternalInvoicingParty(
            false, PartyPersonType.Juridica, PartyIdentificationType.Nit, "", "Verde Esencial S.A.S.", "", null, null, "CO", "", ""),
        ["customer_identification_missing", "customer_city_missing"],
        []);

    private static ProjectChargeInvoicingFacts Facts(bool confirmed, string blocker) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 1, Guid.CreateVersion7(), null, Guid.CreateVersion7(), "COP",
            new DateOnly(2026, 12, 23), new ProjectChargeAmounts(0m, 0m, 0m, 0m), [], [blocker], CanBePrepared: false,
            IsConfirmed: confirmed, new ProjectBillingAccount("Bancolombia", Account, "COP"), Guid.CreateVersion7(), "Walter",
            "Anticipo", "Cobro 1.");

    private static async Task<string[]> CodesAsync(ProjectChargeInvoicingFacts facts)
    {
        var charges = new InvoicingProjectCharges(new ProjectChargeInvoiceSource(new FakeProjects(facts), new FakeQuotations()));
        var reference = await charges.GetAsync(Guid.CreateVersion7(), facts.ProjectId, facts.ChargeId, TestContext.Current.CancellationToken);
        return [.. reference.Missing.Select(missing => missing.Code)];
    }

    [Fact]
    public async Task AChargeThatIsNotConfirmedOnlySaysSo() =>
        Assert.Equal(["projects.charge.not_confirmed"], await CodesAsync(Facts(false, "projects.charge.not_confirmed")));

    [Fact]
    public async Task AConfirmedChargeAlsoSaysWhatTheCustomerLacks() =>
        Assert.Equal(
            ["projects.charge.nothing_to_bill", "customer_identification_missing", "customer_city_missing"],
            await CodesAsync(Facts(true, "projects.charge.nothing_to_bill")));

    [Fact]
    public void TheDataOfAChargeIsNotPrinted() =>
        Assert.Equal("ProjectChargeInvoiceData { }", new ProjectChargeInvoiceData(Facts(true, "x"), Incomplete).ToString());

    private sealed class FakeProjects(ProjectChargeInvoicingFacts facts) : IProjectChargeInvoicing
    {
        public Task<ProjectChargeInvoicingFacts> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
            Task.FromResult(facts);
    }

    private sealed class FakeQuotations : IExternalProjectInvoicing
    {
        public Task<ExternalProjectInvoicing> GetAsync(ExternalProjectInvoicingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Incomplete);
    }
}
