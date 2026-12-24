using Modules.Invoicing.Application;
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

    private static Task<InvoicingProjectCharge> ReadAsync(ProjectChargeInvoicingFacts facts, ExternalProjectInvoicing external) =>
        new InvoicingProjectCharges(
                new ProjectChargeInvoiceSource(new FakeProjects(facts), new FakeQuotations(external)), new NoElectronicInvoicing())
            .GetAsync(
                new InvoicingProjectChargeKey(Guid.CreateVersion7(), facts.ProjectId, facts.ChargeId),
                TestContext.Current.CancellationToken);

    private static async Task<string[]> CodesAsync(ProjectChargeInvoicingFacts facts) =>
        [.. (await ReadAsync(facts, Incomplete)).Missing.Select(missing => missing.Code)];

    // Tarjeta 677: Facturación electrónica no ve el dominio de Proyectos, así que su tope del número va escrito aparte.
    [Fact]
    public void TheNumberLimitIsTheOneOfTheCharge() =>
        Assert.Equal(ProjectCharge.InvoiceNumberMaxLength, ResolveProjectChargeInvoiceValidator.NumberMaxLength);

    [Fact]
    public async Task AChargeThatIsNotConfirmedOnlySaysSo() =>
        Assert.Equal(["projects.charge.not_confirmed"], await CodesAsync(Facts(false, "projects.charge.not_confirmed")));

    [Fact]
    public async Task AConfirmedChargeAlsoSaysWhatTheCustomerLacks() =>
        Assert.Equal(
            ["projects.charge.nothing_to_bill", "customer_identification_missing", "customer_city_missing"],
            await CodesAsync(Facts(true, "projects.charge.nothing_to_bill")));

    [Fact]
    public async Task TheDataOfAChargeIsNotPrinted()
    {
        Assert.Equal("ProjectChargeInvoiceData { }", new ProjectChargeInvoiceData(Facts(true, "x"), Incomplete).ToString());

        var charge = await ReadAsync(Facts(true, "x"), Incomplete);

        Assert.Equal("InvoicingProjectCharge { }", charge.ToString());
        Assert.Equal("InvoicingBilledParty { }", charge.BilledParty.ToString());
    }

    [Fact]
    public async Task TheSnapshotCarriesWhatTheProviderNeeds()
    {
        var variant = Guid.CreateVersion7();
        var rate = Guid.CreateVersion7();
        var facts = Facts(true, "projects.charge.pre_invoice_not_accepted") with
        {
            Version = 4,
            Lines =
            [
                new ProjectInvoiceLine(
                    new ProjectInvoiceService(Guid.CreateVersion7(), "Desarrollo", variant, true, 19, 1_000_000m), 1_000_000m,
                    190_000m),
            ],
            Concept = "Anticipo",
        };
        var external = Incomplete with
        {
            Withholdings = [new ExternalInvoicingWithholding(rate, "ReteFuente", "Retefuente", 110_000m, 11m)],
        };

        var charge = await ReadAsync(facts, external);

        Assert.Equal([new InvoicingChargeLine(variant, "Anticipo (Desarrollo)", 1_000_000m, 19, 190_000m)], charge.Lines);
        Assert.Equal([new InvoicingChargeWithholding(rate, "ReteFuente", "Retefuente", 11m, 110_000m)], charge.Withholdings);
        Assert.Equal(("Bancolombia", Account), (charge.BankName, charge.AccountNumber));
        Assert.Equal((facts.ResponsibleMemberId, "Walter", 4L), (charge.ResponsibleMemberId, charge.ResponsibleName, charge.Version));
        Assert.Equal(["projects.charge.pre_invoice_not_accepted"], charge.Blockers);
        Assert.Equal(
            ["projects.charge.pre_invoice_not_accepted", "customer_identification_missing", "customer_city_missing"],
            charge.Missing.Select(missing => missing.Code));
    }

    private sealed class FakeProjects(ProjectChargeInvoicingFacts facts) : IProjectChargeInvoicing
    {
        public Task<ProjectChargeInvoicingFacts> GetAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
            Task.FromResult(facts);
    }

    private sealed class FakeQuotations(ExternalProjectInvoicing external) : IExternalProjectInvoicing
    {
        public Task<ExternalProjectInvoicing> GetAsync(ExternalProjectInvoicingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(external);
    }
}
