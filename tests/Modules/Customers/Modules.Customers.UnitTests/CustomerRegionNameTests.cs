using System.Reflection;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using static Modules.Customers.UnitTests.CustomerWriteDoubles;

namespace Modules.Customers.UnitTests;

/// <summary>
/// La región (provincia) en texto libre de un país sin catálogo de regiones (spec 2026-11-29): forma, carril de país,
/// exclusión con <c>regionId</c>, catálogo del país, persistencia en el agregado y lectura en el detalle.
/// </summary>
public sealed class CustomerRegionNameTests
{
    private static readonly Guid MadridId = Guid.Parse("01900000-0000-7000-8000-0000000000a1");

    private static readonly CustomerRegionRef Madrid = new(MadridId, "ES", "Madrid");

    private static readonly EngagementTestBed.Context Manager =
        new(CustomerWriteDoubles.Tenant, EngagementTestBed.UserA, EngagementTestBed.Manager);

    private static CreateCustomerCommand Create(
        string country = "FR", string? regionName = null, Guid? regionId = null, IReadOnlyList<NewCustomerBillingProfile>? profiles = null) =>
        new(CustomerWriteDoubles.Tenant, "Laura Pérez", null, "PASAPORTE", "X1234567", "+33 1 00 00 00 00", "laura@verde.fr", "Rue 1", country, null,
            "Lyon", Classification.Id.Value, false, RegionId: regionId, BillingProfiles: profiles, RegionName: regionName);

    private static NewCustomerBillingProfile Profile(string country, string? regionName) =>
        new("Verde SARL", "Juridica", "TAX_ID", "123456789", "3001234567", "f@verde.fr", "Rue 2", country, null, "Lyon", null, null, false, true,
            regionName);

    private static CreateCustomerHandler NewCreate(FakeCustomerRepository customers) =>
        new(customers, new Classifications([]), new EngagementTestBed.FakeTags(), new TaxRates(), new Geography([], Madrid),
            new FakeCustomerCompanyDirectory([]), new UnitOfWork(), new RecordingAudit(), new Cucs([]), Manager, new FixedClock(),
            new CreateCustomerValidator(), new PlusNormalizer(), new TenantDirectory());

    private static Customer Foreign(string country = "FR", string? regionName = null) =>
        Customer.Create(
            CustomerId.New(), CustomerWriteDoubles.Tenant, "CLI00000001", "Verde Esencial", null, null, null, null,
            new CustomerContactInfo { Phone = "+33100000000", Email = "v@verde.fr", Address = "Rue 1", Country = country, CityName = "Lyon", RegionName = regionName },
            new CustomerCommercialInfo { ClassificationId = Classification.Id }, Now, new PlusNormalizer());

    // ---------- Dominio

    [Fact]
    public void TheDomainTrimsTheRegionNameAndTreatsBlankAsNull()
    {
        Assert.Equal("Île-de-France", Foreign(regionName: "  Île-de-France ").RegionName);
        Assert.Null(Foreign(regionName: "   ").RegionName);
    }

    [Fact]
    public void TheDomainRejectsAColombianRegionName()
    {
        var failure = Assert.Throws<CustomersDomainException>(() =>
            Customer.Create(
                CustomerId.New(), CustomerWriteDoubles.Tenant, "CLI00000001", "Verde", null, null, null, null,
                new CustomerContactInfo { Phone = "3001234567", Country = "CO", CityId = CityId, RegionName = "Antioquia" },
                new CustomerCommercialInfo { ClassificationId = Classification.Id }, Now, new PlusNormalizer()));

        Assert.Equal("customers.customer.region_name_lane_invalid", failure.Code);
    }

    [Fact]
    public void TheDomainRejectsARegionNameLongerThanTheMaximum()
    {
        var failure = Assert.Throws<CustomersDomainException>(() => Foreign(regionName: new string('x', 121)));

        Assert.Equal("customers.customer.region_name_too_long", failure.Code);
    }

    [Fact]
    public void TheDomainRejectsARegionIdTogetherWithARegionName()
    {
        var failure = Assert.Throws<CustomersDomainException>(() =>
            Customer.Create(
                CustomerId.New(), CustomerWriteDoubles.Tenant, "CLI00000001", "Verde", null, null, null, null,
                new CustomerContactInfo { Phone = "+33100000000", Country = "FR", CityName = "Lyon", RegionId = MadridId, RegionName = "Bretagne" },
                new CustomerCommercialInfo { ClassificationId = Classification.Id }, Now, new PlusNormalizer()));

        Assert.Equal("customers.region.ambiguous", failure.Code);
    }

    [Fact]
    public void AnUpdateWithoutRegionNameClearsTheStoredOne()
    {
        var customer = Foreign(regionName: "Bretagne");

        customer.Update(
            "Verde Esencial", null, null, null,
            new CustomerContactInfo { Phone = "+33100000000", Email = "v@verde.fr", Address = "Rue 1", Country = "FR", CityName = "Lyon" },
            new CustomerCommercialInfo { ClassificationId = Classification.Id }, Classification.Prefix, Now, new PlusNormalizer());

        Assert.Null(customer.RegionName);
    }

    [Fact]
    public void AnAddressAndABillingProfileStoreAndGuardTheRegionName()
    {
        var customer = Foreign();

        customer.AddAddress(
            new CustomerAddressDetails { Name = "Sede", Address = "Rue 3", Country = "FR", CityName = "Nantes", RegionName = " Pays de la Loire " }, false, Now);
        var address = Assert.Single(customer.Addresses);
        Assert.Equal("Pays de la Loire", address.RegionName);

        var colombian = Assert.Throws<CustomersDomainException>(() => customer.AddAddress(
            new CustomerAddressDetails { Name = "Bodega", Address = "Calle 1", Country = "CO", CityId = CityId, RegionName = "Antioquia" }, false, Now));
        Assert.Equal("customers.address.region_name_lane_invalid", colombian.Code);

        var ambiguous = Assert.Throws<CustomersDomainException>(() => customer.AddAddress(
            new CustomerAddressDetails { Name = "Sede 2", Address = "Rue 4", Country = "FR", CityName = "Nantes", RegionId = MadridId, RegionName = "X" }, false, Now));
        Assert.Equal("customers.region.ambiguous", ambiguous.Code);

        var (profile, _) = customer.EnsureBillingProfile(
            new CustomerBillingProfileDetails
            {
                Name = "Verde SARL", PersonType = "Juridica", IdentificationType = "TAX_ID", IdentificationNumber = "123456789",
                Address = "Rue 2", Country = "FR", CityName = "Lyon", RegionName = "Auvergne"
            },
            true, Now);
        Assert.Equal("Auvergne", profile.RegionName);

        var tooLong = Assert.Throws<CustomersDomainException>(() => customer.EnsureBillingProfile(
            new CustomerBillingProfileDetails
            {
                Name = "Verde SARL 2", PersonType = "Juridica", IdentificationType = "TAX_ID", IdentificationNumber = "123456780",
                Address = "Rue 2", Country = "FR", CityName = "Lyon", RegionName = new string('x', 121)
            },
            false, Now));
        Assert.Equal("customers.billing_profile.region_name_too_long", tooLong.Code);
    }

    // ---------- Validadores

    [Theory]
    [InlineData("CO")]
    [InlineData("co")]
    [InlineData("")]
    public void AColombianCreateWithARegionNameFailsValidationOnRegionName(string country)
    {
        var result = new CreateCustomerValidator().Validate(Create(country, "Antioquia"));

        Assert.Contains(result.Errors, error => error.PropertyName == "RegionName");
    }

    [Fact]
    public void ARegionNameLongerThanTheMaximumFailsValidationOnRegionName()
    {
        var result = new CreateCustomerValidator().Validate(Create("FR", new string('x', 121)));

        Assert.Contains(result.Errors, error => error.PropertyName == "RegionName");
        Assert.True(new CreateCustomerValidator().Validate(Create("FR", new string('x', 120))).IsValid);
    }

    [Fact]
    public void AColombianAddressOrProfileWithARegionNameFailsValidation()
    {
        var address = new AddCustomerAddressCommand(
            CustomerWriteDoubles.Tenant, Guid.NewGuid(), "Bodega", "Calle 1", CityId, null, false, RegionName: "Antioquia");
        var profile = new CreateCustomerValidator().Validate(
            Create("FR", null, null, [Profile("CO", "Antioquia")]));

        Assert.Contains(new AddCustomerAddressValidator().Validate(address).Errors, error => error.PropertyName == "RegionName");
        Assert.Contains(profile.Errors, error => error.PropertyName == "BillingProfiles[0].RegionName");
    }

    // ---------- Altas

    [Fact]
    public async Task ACountryWithoutCatalogStoresTheTrimmedRegionName()
    {
        var customers = new FakeCustomerRepository();

        await NewCreate(customers).HandleAsync(Create("FR", "  Bretagne "), TestContext.Current.CancellationToken);

        var customer = Assert.Single(customers.Added);
        Assert.Equal("Bretagne", customer.RegionName);
        Assert.Null(customer.RegionId);
    }

    [Fact]
    public async Task ACountryWithCatalogRejectsTheRegionName()
    {
        var customers = new FakeCustomerRepository();

        var failure = await Assert.ThrowsAsync<CustomersDomainException>(() =>
            NewCreate(customers).HandleAsync(Create("ES", "Madrid"), TestContext.Current.CancellationToken));

        Assert.Equal("customers.customer.region_name_not_allowed", failure.Code);
        Assert.Equal(["RegionName"], failure.FieldErrors.Keys);
        Assert.Empty(customers.Added);
    }

    [Fact]
    public async Task ARegionIdAndARegionNameTogetherAreAmbiguous()
    {
        var customers = new FakeCustomerRepository();

        var failure = await Assert.ThrowsAsync<CustomersDomainException>(() =>
            NewCreate(customers).HandleAsync(Create("ES", "Madrid", MadridId), TestContext.Current.CancellationToken));

        Assert.Equal("customers.region.ambiguous", failure.Code);
        Assert.Equal(["RegionName"], failure.FieldErrors.Keys);
        Assert.Empty(customers.Added);
    }

    [Fact]
    public async Task ABillingProfileOfTheCreateStoresOrRejectsTheRegionNameWithItsIndexedKey()
    {
        var stored = new FakeCustomerRepository();
        await NewCreate(stored).HandleAsync(Create("FR", null, null, [Profile("FR", "Bretagne")]), TestContext.Current.CancellationToken);
        Assert.Equal("Bretagne", Assert.Single(Assert.Single(stored.Added).BillingProfiles).RegionName);

        var rejected = new FakeCustomerRepository();
        var failure = await Assert.ThrowsAsync<CustomersDomainException>(() =>
            NewCreate(rejected).HandleAsync(Create("FR", null, null, [Profile("ES", "Madrid")]), TestContext.Current.CancellationToken));
        Assert.Equal("customers.billing_profile.region_name_not_allowed", failure.Code);
        Assert.Equal(["BillingProfiles[0].RegionName"], failure.FieldErrors.Keys);
    }

    [Fact]
    public async Task AnAddressStoresOrRejectsTheRegionName()
    {
        var customer = Foreign();
        var customers = new FakeCustomerRepository();
        customers.Known.Add(customer);
        var handler = new AddCustomerAddressHandler(
            customers, new Classifications([]), new EngagementTestBed.FakeTags(), new TaxRates(), new Geography([], Madrid),
            new FakeCustomerCompanyDirectory([customer]), new UnitOfWork(), Manager, new FixedClock(), new AddCustomerAddressValidator());

        var dto = await handler.HandleAsync(
            new AddCustomerAddressCommand(
                CustomerWriteDoubles.Tenant, customer.Id.Value, "Sede", "Rue 3", null, null, false, "FR", "Nantes", RegionName: "Pays de la Loire"),
            TestContext.Current.CancellationToken);
        Assert.Equal("Pays de la Loire", Assert.Single(dto.Addresses).RegionName);

        var failure = await Assert.ThrowsAsync<CustomersDomainException>(() => handler.HandleAsync(
            new AddCustomerAddressCommand(
                CustomerWriteDoubles.Tenant, customer.Id.Value, "Sede 2", "Calle 2", null, null, false, "ES", "Madrid", RegionName: "Madrid"),
            TestContext.Current.CancellationToken));
        Assert.Equal("customers.address.region_name_not_allowed", failure.Code);
    }

    // ---------- Lectura y conservación

    [Fact]
    public async Task TheDetailCarriesTheRegionNameOfTheCustomerItsAddressesAndItsProfiles()
    {
        var customer = Foreign(regionName: "Bretagne");
        customer.AddAddress(
            new CustomerAddressDetails { Name = "Sede", Address = "Rue 3", Country = "FR", CityName = "Nantes", RegionName = "Pays de la Loire" }, false, Now);
        customer.EnsureBillingProfile(
            new CustomerBillingProfileDetails
            {
                Name = "Verde SARL", PersonType = "Juridica", IdentificationType = "TAX_ID", IdentificationNumber = "123456789",
                Address = "Rue 2", Country = "FR", CityName = "Lyon", RegionName = "Auvergne"
            },
            true, Now);
        var customers = new FakeCustomerRepository();
        customers.Known.Add(customer);
        var handler = new GetCustomerHandler(
            customers, new Classifications([]), new EngagementTestBed.FakeTags(), new TaxRates(), new Geography([], Madrid),
            new FakeCustomerCompanyDirectory([customer]), Manager);

        var dto = await handler.HandleAsync(
            new GetCustomerQuery(CustomerWriteDoubles.Tenant, customer.Id.Value), TestContext.Current.CancellationToken);

        Assert.Equal("Bretagne", dto.RegionName);
        Assert.Equal("Pays de la Loire", Assert.Single(dto.Addresses).RegionName);
        Assert.Equal("Auvergne", Assert.Single(dto.BillingProfiles).RegionName);
    }

    [Fact]
    public async Task TheDetailOfACustomerWithoutRegionNameHasNull()
    {
        var customer = Foreign();
        var customers = new FakeCustomerRepository();
        customers.Known.Add(customer);
        var handler = new GetCustomerHandler(
            customers, new Classifications([]), new EngagementTestBed.FakeTags(), new TaxRates(), new Geography([], Madrid),
            new FakeCustomerCompanyDirectory([customer]), Manager);

        var dto = await handler.HandleAsync(
            new GetCustomerQuery(CustomerWriteDoubles.Tenant, customer.Id.Value), TestContext.Current.CancellationToken);

        Assert.Null(dto.RegionName);
    }

    [Fact]
    public async Task ARowOfTheExcelWithoutCityKeepsTheRegionName()
    {
        var customer = Foreign(regionName: "Bretagne");
        var repository = new FakeCustomerRepository();
        repository.Known.Add(customer);
        var row = new ExcelCustomerRow(
            2, customer.Cuc, "Verde Esencial 2", null, null, null, "+33100000000", null, "Rue 2", null, null, null, null, "No");
        var handler = new ImportCustomersHandler(
            repository, new FakeCustomerCompanyDirectory([customer]), new EngagementTestBed.FakeTags(), new Classifications([]),
            new Geography([], Madrid), new TaxRates(), new SequentialCucs(), new StubImporter(row),
            new UnitOfWork(), new RecordingAudit(),
            new EngagementTestBed.Context(CustomerWriteDoubles.Tenant, EngagementTestBed.UserA, CustomersPermissions.CustomerImport),
            new FixedClock(), new TenantDirectory(), new PlusNormalizer(), new CustomerImportLimits(10_000));

        var response = await handler.HandleAsync(
            new ImportCustomersCommand(CustomerWriteDoubles.Tenant, "clientes.xlsx", 10, new MemoryStream([1])), CancellationToken.None);

        Assert.Empty(response.Errors);
        Assert.Equal("Bretagne", customer.RegionName);
    }

    [Fact]
    public async Task CompletingFromTheStoreInTheSameCountryKeepsTheRegionName()
    {
        var customer = Customer.CreateIncompleteFromExternalSale(
            CustomerId.New(), CustomerWriteDoubles.Tenant, "Laura", "+33612345678", null, "FR", Now, new PlusNormalizer());
        typeof(Customer).GetProperty(nameof(Customer.CityName), BindingFlags.Public | BindingFlags.Instance)!.SetValue(customer, "Lyon");
        typeof(Customer).GetProperty(nameof(Customer.RegionName), BindingFlags.Public | BindingFlags.Instance)!.SetValue(customer, "Bretagne");
        var repository = new FakeCustomerRepository { Existing = customer };
        var provisioning = new CustomerProvisioning(
            repository, new Classifications([]), new Geography([]), new UnitOfWork(), new RecordingAudit(), new Cucs([]),
            new FixedClock(), new CreateCustomerValidator(), new PlusNormalizer(), new TenantDirectory());

        await provisioning.CompleteFromStoreAsync(
            CustomerWriteDoubles.Tenant,
            customer.Id.Value,
            new CompleteCustomerData(
                "Laura", "PASAPORTE", "X1234567", "+33612345678", "laura@verde.fr", "Rue 1", "FR", null, "Paris", Classification.Id.Value),
            Guid.CreateVersion7(),
            TestContext.Current.CancellationToken);

        Assert.True(customer.IsComplete);
        Assert.Equal("Bretagne", customer.RegionName);
    }

    private sealed class StubImporter(params ExcelCustomerRow[] rows) : IExcelCustomerImporter
    {
        public ExcelCustomerImportFile Parse(Stream content, int maxRows, CancellationToken cancellationToken) => new(true, rows);
    }

    private sealed class SequentialCucs : ICucGenerator
    {
        public Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<long> NextBatchAsync(Guid tenantId, int count, CancellationToken cancellationToken) => Task.FromResult(100L);
    }
}
