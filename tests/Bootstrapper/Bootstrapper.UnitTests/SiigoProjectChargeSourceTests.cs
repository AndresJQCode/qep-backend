using Modules.Customers.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;

namespace Bootstrapper.UnitTests;

/// <summary>El cobro de un proyecto como lo arma Siigo (spec 2026-12-23, tarjeta 676). Projects y Quotations son dobles de sus contratos; la
/// ciudad y el teléfono salen del mismo lector que los de un pedido.</summary>
public sealed class SiigoProjectChargeSourceTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid ChargeId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ResponsibleId = Guid.CreateVersion7();
    private static readonly Guid CityId = Guid.CreateVersion7();
    private static readonly Guid Variant = Guid.CreateVersion7();
    private static readonly Guid ExemptVariant = Guid.CreateVersion7();
    private static readonly Guid Rate = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 23);

    [Fact]
    public async Task TheChargeBecomesTheInputOfTheBuilder()
    {
        var facts = new ProjectChargeInvoicingFacts(
            ProjectId, ChargeId, 3, Guid.CreateVersion7(), null, CompanyId, "COP", Today,
            new ProjectChargeAmounts(1_760_000m, 146_666.67m, 1_613_333.33m, 27_866.67m),
            [
                Line("Desarrollo", Variant, 19, 146_666.67m, 27_866.67m),
                Line("Capacitación", ExemptVariant, 0, 1_613_333.33m, 0m),
            ],
            [],
            CanBePrepared: true,
            IsConfirmed: true,
            new ProjectBillingAccount("Bancolombia", "000-123456", "COP"),
            ResponsibleId,
            "Walter Trabajador",
            "Horas trabajadas",
            "Cobro 12. Horas trabajadas. Proyecto Portal.");
        var external = new ExternalProjectInvoicing(
            new ExternalInvoicingParty(
                false, PartyPersonType.Juridica, PartyIdentificationType.Nit, "900.123.456-7", "Verde Esencial S.A.S.", "Calle 10", CityId,
                null, "CO", "compras@verde.co", "3109352187"),
            [],
            [new ExternalInvoicingWithholding(Rate, "ReteFuente", "Retefuente", 193_600m, 11m)]);
        var source = new SiigoProjectChargeSource(
            new ProjectChargeInvoiceSource(new FakeProjects(facts), new FakeQuotations(external)),
            new SiigoBilledPartyReader(new FakeGeography(), new FakeSplitter()));

        var input = await source.GetAsync(TenantId, ProjectId, ChargeId, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                new SiigoInvoiceLineInput(Variant, "Horas trabajadas (Desarrollo)", 1m, 146_666.67m, 0m, 19, 27_866.67m),
                new SiigoInvoiceLineInput(ExemptVariant, "Horas trabajadas (Capacitación)", 1m, 1_613_333.33m, 0m, 0, 0m),
            ],
            input.Lines);
        Assert.Equal((ChargeId, "COP", Today, false), (input.OrderId, input.Currency, input.Today, input.CashOnDelivery));
        Assert.Equal(
            (0m, 0m, 0, 1_787_866.67m, 1_787_866.67m, 193_600m, 1_594_266.67m),
            (input.FreightSubtotal, input.FreightTaxAmount, input.FreightTaxPercentage, input.ProductsTotal, input.Total,
                input.RetentionAmount, input.NetTotal));
        Assert.Equal([new SiigoWithholdingInput(Rate, "ReteFuente", "Retefuente", 193_600m, 11m)], input.Withholdings);
        Assert.Empty(input.PaymentProofs);
        Assert.Equal("BANCOLOMBIA|000123456", input.BillingAccountKey);
        Assert.Null(input.BuyerNotes);
        Assert.Equal((CompanyId, 3L, ResponsibleId, "Walter Trabajador"),
            (input.CompanyId!.Value, input.OrderVersion, input.AdvisorMembershipId, input.AdvisorLabel));
        Assert.Equal("Cobro 12. Horas trabajadas. Proyecto Portal.", input.Observations);
        Assert.Equal(("11001", "11", SiigoIdentificationKind.Nit), (input.BilledParty.CityCode, input.BilledParty.StateCode, input.BilledParty.IdentificationType));
        Assert.Equal(new SiigoPhone(null, "3109352187"), input.BilledParty.Phone);
    }

    private static ProjectInvoiceLine Line(string type, Guid variant, int tax, decimal @base, decimal taxAmount) =>
        new(new ProjectInvoiceService(Guid.CreateVersion7(), type, variant, true, tax, @base), @base, taxAmount);

    private sealed class FakeProjects(ProjectChargeInvoicingFacts facts) : IProjectChargeInvoicing
    {
        public Task<ProjectChargeInvoicingFacts> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
            Task.FromResult(facts);
    }

    private sealed class FakeQuotations(ExternalProjectInvoicing external) : IExternalProjectInvoicing
    {
        public Task<ExternalProjectInvoicing> GetAsync(ExternalProjectInvoicingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(external);
    }

    private sealed class FakeGeography : ISiigoGeographyLookup
    {
        public Task<SiigoCityCodes?> FindCodesAsync(Guid cityId, CancellationToken cancellationToken) =>
            Task.FromResult<SiigoCityCodes?>(new SiigoCityCodes("11001", "11"));

        public Task<SiigoForeignCityLookup> FindForeignCodesAsync(string countryCode, string cityText, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSplitter : IPhoneNumberSplitter
    {
        public PhoneNumberParts? Split(string? phone, string? defaultRegion = null) => null;
    }
}
