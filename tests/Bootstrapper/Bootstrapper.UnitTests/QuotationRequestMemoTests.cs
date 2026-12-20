using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Companies.Domain;
using Modules.Customers.Application;
using Modules.Customers.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Los tres adaptadores de Quotations que leen el cliente o la empresa (el del cliente, el de la empresa y el de las
/// retenciones) comparten un solo memo por request: la misma fila no viaja dos veces a la base. Los tres se arman con el
/// mismo <c>QuotationRequestMemo</c>, como en un mismo scope.
/// </summary>
public sealed class QuotationRequestMemoTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000005781");
    private static readonly Guid CityId = Guid.Parse("01900000-0000-7000-8000-000000005782");

    [Fact]
    public async Task TheCustomerLookupAndTheWithholdingLookupReadTheCustomerOnce()
    {
        var customer = NewCustomer();
        var customers = new FakeCustomerRepository(customer);
        var memo = new QuotationRequestMemo(customers, new FakeCompanyRepository());
        var customerLookup = new QuotationCustomerLookup(customers, memo, new EmptyGeography(), new EmptyRates(), companies: null!);
        var withholdingLookup = NewWithholdingLookup(memo);
        var ct = TestContext.Current.CancellationToken;

        var found = await customerLookup.FindAsync(TenantId, customer.Id.Value, ct);
        await withholdingLookup.IsWithholdingAgentAsync(TenantId, customer.Id.Value, "CO", "ReteICA", CityId, ct);

        Assert.NotNull(found);
        Assert.Equal(1, customers.FindCalls);
    }

    [Fact]
    public async Task TheCompanyLookupAndTheWithholdingLookupReadTheCompanyOnce()
    {
        var company = NewCompany();
        var companies = new FakeCompanyRepository(company);
        var memo = new QuotationRequestMemo(new FakeCustomerRepository(), companies);
        var companyLookup = new QuotationCompanyLookup(memo);
        var withholdingLookup = NewWithholdingLookup(memo);
        var ct = TestContext.Current.CancellationToken;

        var found = await companyLookup.FindAsync(TenantId, company.Id.Value, ct);
        await withholdingLookup.ForCompanyMunicipalAsync(TenantId, company.Id.Value, "CO", CityId, new DateOnly(2026, 12, 19), ct);

        Assert.NotNull(found);
        Assert.Equal(1, companies.FindCalls);
    }

    // El memo guarda también el «no existe»: preguntar otra vez en el mismo request daría lo mismo.
    [Fact]
    public async Task AnUnknownCustomerIsAskedOnceAcrossLookups()
    {
        var customers = new FakeCustomerRepository();
        var memo = new QuotationRequestMemo(customers, new FakeCompanyRepository());
        var customerLookup = new QuotationCustomerLookup(customers, memo, new EmptyGeography(), new EmptyRates(), companies: null!);
        var withholdingLookup = NewWithholdingLookup(memo);
        var unknown = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;

        var found = await customerLookup.FindAsync(TenantId, unknown, ct);
        var isAgent = await withholdingLookup.IsWithholdingAgentAsync(TenantId, unknown, "CO", "ReteICA", CityId, ct);

        Assert.Null(found);
        Assert.False(isAgent);
        Assert.Equal(1, customers.FindCalls);
    }

    private static QuotationWithholdingLookup NewWithholdingLookup(QuotationRequestMemo memo) =>
        new(memo, new FakeTaxRateRepository(), new NoTaxUnitValues());

    private static Customer NewCustomer() =>
        Customer.Create(
            CustomerId.New(),
            TenantId,
            "CLI05781001",
            "Verde Esencial S.A.S.",
            null,
            new CustomerAddressDetails { Name = "Principal", Address = "Calle 10 # 45-12", CityId = CityId },
            new CustomerIdentification { Type = IdentificationType.Nit, Number = "900.123.456-1" },
            null,
            new CustomerContactInfo
            {
                Phone = "310 935 2187",
                Email = "compras@verde.co",
                Address = "Calle 10 # 45-12",
                Country = Customer.ColombiaCountryCode,
                CityId = CityId
            },
            new CustomerCommercialInfo
            {
                ClassificationId = new ClientClassificationId(Guid.Parse("01900000-0000-7000-8000-000000005783")),
                VatSurplus = false
            },
            Now);

    private static Company NewCompany() =>
        Company.Create(
            CompanyId.New(), TenantId, "Verde S.A.S.",
            [new CompanyBankAccount { BankName = "Bancolombia", AccountNumber = "CTA-1", Currency = "COP" }],
            "900.111.222-3", Company.ColombiaCountryCode, CompanyDocumentType.Nit, CityId, null,
            CompanyContactInfo.Empty, Now);

    private sealed class NoTaxUnitValues : ITaxUnitValueRepository
    {
        public Task<IReadOnlyList<TaxUnitValue>> ListAsync(string? country, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaxUnitValue>>([]);

        public Task<TaxUnitValue?> FindAsync(string country, int year, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> AnyAsync(string country, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(TaxUnitValue value) => throw new NotSupportedException();
    }

    private sealed class EmptyRates : ICustomerTaxRateLookup
    {
        public Task<IReadOnlyDictionary<Guid, CustomerTaxRateRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taxRateIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerTaxRateRef>>(new Dictionary<Guid, CustomerTaxRateRef>());

        public Task<IReadOnlyList<CustomerTaxRateRef>> ListWithholdingAsync(
            Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class EmptyGeography : ICustomerGeographyLookup
    {
        public Task<CustomerCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken) =>
            Task.FromResult<CustomerCityRef?>(null);

        public bool HasRegionCatalog(string country) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, CustomerRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerRegionRef>>(new Dictionary<Guid, CustomerRegionRef>());

        public Task<IReadOnlyDictionary<Guid, CustomerCityRef>> FindCitiesAsync(
            IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CustomerCityRef>>(new Dictionary<Guid, CustomerCityRef>());

        public Task<CustomerCityRef?> FindCityByNameAsync(
            string departmentName, string cityName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentDto>> ListDepartmentsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentWithCitiesDto>> ListDepartmentsWithCitiesAsync(
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> ListCityIdsByDepartmentsAsync(
            IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
