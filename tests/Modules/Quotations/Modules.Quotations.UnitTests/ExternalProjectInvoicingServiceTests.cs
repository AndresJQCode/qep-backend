using BuildingBlocks.Domain.Taxes;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>A quién se le factura un cobro de proyecto, qué le falta y qué retenciones aplican (spec 2026-12-23, tarjeta 676). La base es la
/// de la mesa 16 ya con el anticipo descontado: 146.666,67 y 1.613.333,33 de servicios, 1.760.000 en total.</summary>
public sealed class ExternalProjectInvoicingServiceTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid Company = Guid.CreateVersion7();
    private static readonly Guid Medellin = Guid.CreateVersion7();
    private static readonly Guid Bogota = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly ExternalProjectInvoicingLine[] Lines = [new(146_666.67m, true), new(1_613_333.33m, true)];

    private readonly ProjectPricingFixtures _fixtures = new();
    private readonly StubQuotationWithholdingLookup _withholdings = new();
    private readonly StubTenantDirectory _tenants = new();

    private static WithholdingRate SourceRetention(decimal? minimumBase = null, decimal? unit = null) =>
        new(Guid.CreateVersion7(), "ReteFuente servicios", "Retefuente", "CO", 11m, minimumBase, minimumBase is null ? null : "UVT", unit)
        {
            AppliesTo = WithholdingScope.Services,
        };

    private static QuotationCustomerRef Customer(
        string? identification = "900123456", Guid? cityId = null, string? country = "CO", string? cityName = null, string? personType = null) =>
        new(
            ClientId, Tenant, "CUC-1", true, "Verde Esencial S.A.S.", "3109352187", "Calle 10", false, false,
            CityId: cityId, CityName: cityName, IdentificationNumber: identification,
            IdentificationType: identification is null ? null : "NIT", PersonType: personType, Country: country);

    private Quotation Quoted(params WithholdingRate[] rates) => QuotedIn("CO", rates);

    private Quotation QuotedIn(string country, params WithholdingRate[] rates)
    {
        var lead = new MemberId(Guid.CreateVersion7());
        var estimator = new MemberId(Guid.CreateVersion7());
        var now = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Tenant, "COT-2026-0001", ClientId, lead,
            new ProjectPlanHeader("Portal", "Un portal", estimator.Value, null), "COP", false, rates, lead, now);
        quotation.ReplaceProjectPlanScope(_fixtures.UnpricedScope(), estimator, now);
        quotation.SubmitProjectScope(estimator, now);
        quotation.ApplyProjectPricing(
            _fixtures.Edit(),
            new QuotationBillingAccount
            {
                CompanyId = Company,
                BankName = "Bancolombia",
                AccountNumber = "100",
                Currency = "COP",
                Country = country,
                CityId = Medellin,
            },
            new DateOnly(2027, 1, 20), MunicipalContext.None, _fixtures.ServiceTypes, lead, now);
        return quotation;
    }

    private Task<ExternalProjectInvoicing> ReadAsync(
        QuotationCustomerRef customer, Quotation? quotation, IReadOnlyList<ExternalProjectInvoicingLine>? lines = null,
        string currency = "COP", decimal total = 1_787_866.67m)
    {
        var service = new ExternalProjectInvoicingService(
            new StubQuotationRepository(quotation ?? Quoted()),
            new StubQuotationCustomerLookup(customer),
            _tenants,
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>
            {
                [Company] = new(Company, "QCode S.A.S.", "900", "NIT", "CO", true, null, null, [], Medellin),
            }),
            _withholdings);
        return service.GetAsync(
            new ExternalProjectInvoicingRequest(Tenant, ClientId, quotation?.Id.Value, Company, currency, Today, lines ?? Lines, total),
            CancellationToken.None);
    }

    private static (string, decimal, decimal)[] Facts(ExternalProjectInvoicing invoicing) =>
        invoicing.Withholdings.Select(value => (value.Name, value.Percentage, value.Amount)).ToArray();

    [Fact]
    public async Task TheRatesOfTheQuotationApplyOverTheBaseOfTheCharge()
    {
        var invoicing = await ReadAsync(Customer(cityId: Medellin), Quoted(SourceRetention()));

        Assert.Equal([("ReteFuente servicios", 11m, 193_600m)], Facts(invoicing));
        Assert.Equal("Verde Esencial S.A.S.", invoicing.BilledParty.Name);
    }

    [Fact]
    public async Task BelowTheMinimumBaseNothingIsWithheld()
    {
        // 40 UVT de 49.799 son 1.991.960, más que la base de 1.760.000 del cobro.
        _withholdings.WithTaxUnit("CO", 49_799m, 2026);
        var invoicing = await ReadAsync(Customer(cityId: Medellin), Quoted(SourceRetention(40m, 49_799m)));

        Assert.Empty(invoicing.Withholdings);
    }

    [Theory]
    // La cotización congeló otra UVT: manda la de hoy. 40 × 40.000 = 1.600.000 retiene; 40 × 50.000 = 2.000.000 no.
    [InlineData(60_000, 40_000, 193_600)]
    [InlineData(30_000, 50_000, 0)]
    public async Task TheMinimumUsesTheTaxUnitOfThisYear(int frozen, int current, int withheld)
    {
        _withholdings.WithTaxUnit("CO", current, 2026);

        var invoicing = await ReadAsync(Customer(cityId: Medellin), Quoted(SourceRetention(40m, frozen)));

        Assert.Equal(withheld, invoicing.Withholdings.Sum(value => value.Amount));
    }

    [Fact]
    public async Task ABlankProjectUsesTheRatesOfItsCustomer()
    {
        var national = SourceRetention();
        var municipal = new WithholdingRate(Guid.CreateVersion7(), "ReteICA Medellín", "ReteICA", "CO", 1m, null, null, null, Medellin);
        var elsewhere = new WithholdingRate(Guid.CreateVersion7(), "ReteICA Bogotá", "ReteICA", "CO", 2m, null, null, null, Bogota);
        _withholdings.WithCustomer(ClientId, national).WithCompanyRate(Company, municipal).WithCompanyRate(Company, elsewhere);

        var notAgent = await ReadAsync(Customer(cityId: Medellin), quotation: null);
        _withholdings.WithAgent(ClientId, "ReteICA", Medellin);
        var agent = await ReadAsync(Customer(cityId: Medellin), quotation: null);

        Assert.Equal([("ReteFuente servicios", 11m, 193_600m)], Facts(notAgent));
        Assert.Equal([("ReteFuente servicios", 11m, 193_600m), ("ReteICA Medellín", 1m, 17_600m)], Facts(agent));
    }

    [Fact]
    public async Task WhatTheCustomerLacksIsToldTogether()
    {
        var nothing = await ReadAsync(Customer(identification: null), quotation: null);
        var abroad = await ReadAsync(Customer(country: "US", cityName: "Miami"), quotation: null);
        var abroadWithoutCity = await ReadAsync(Customer(country: "US"), quotation: null);

        Assert.Equal(["customer_identification_missing", "customer_city_missing"], nothing.Missing);
        Assert.Empty(abroad.Missing);
        Assert.Equal(["customer_city_missing"], abroadWithoutCity.Missing);
    }

    // España: la factura simplificada llega a 400 EUR; el mismo código con que un pedido lo dice.
    [Theory]
    [InlineData("400.00", false)]
    [InlineData("400.01", true)]
    public async Task AFinalConsumerOverTheLimitIsToldWithTheCodeOfAnOrder(string total, bool over)
    {
        var quotation = QuotedIn("ES");
        typeof(Quotation).GetProperty(nameof(Quotation.BillsToFinalConsumer))!.SetValue(quotation, true);

        var invoicing = await ReadAsync(
            Customer(), quotation, currency: "EUR", total: decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(over ? ["order.billing.final_consumer_over_limit"] : [], invoicing.Missing);
    }

    [Fact]
    public async Task ThePersonTypeIsOnlyMissingWhenTheCompanyRequiresIt()
    {
        var notRequired = await ReadAsync(Customer(cityId: Medellin), quotation: null);
        _tenants.Regional = _tenants.Regional! with { PersonTypeRequirement = PersonTypeRequirement.OnOrderApproval };
        var required = await ReadAsync(Customer(cityId: Medellin), quotation: null);
        var filled = await ReadAsync(Customer(cityId: Medellin, personType: "Juridica"), quotation: null);

        Assert.Empty(notRequired.Missing);
        Assert.Equal(["order.order.billed_person_type_required"], required.Missing);
        Assert.Empty(filled.Missing);
    }
}
