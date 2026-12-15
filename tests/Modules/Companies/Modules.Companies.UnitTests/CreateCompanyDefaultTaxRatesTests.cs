using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Companies.UnitTests;

/// <summary>
/// Spec 2026-11-17 §5.3 (R6): crear una empresa colombiana que cobra IVA, o pasar una a «cobra IVA» en Colombia, pide las
/// tasas por defecto después de guardar. Un fallo de la siembra no tumba la respuesta: la empresa es lo que el usuario pidió.
/// </summary>
public sealed class CreateCompanyDefaultTaxRatesTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid SubjectId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid BogotaId = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid MadridRegionId = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid LisbonRegionId = Guid.Parse("01900000-0000-7000-8000-0000000000e2");

    [Fact]
    public async Task AColombianCompanyWithVatAsksForTheDefaultRates()
    {
        var seeder = new RecordingDefaultTaxRates();
        var handler = CreateHandler(new InMemoryCompanyRepository(), seeder);

        await handler.HandleAsync(CreateCommand(chargesVat: null), TestContext.Current.CancellationToken);

        var call = Assert.Single(seeder.Calls);
        Assert.Equal(TenantId, call.TenantId);
        Assert.Equal("CO", call.Country);
        Assert.Equal(SubjectId, call.ActorId);
    }

    [Fact]
    public async Task ACompanyWithoutVatDoesNotAskForThem()
    {
        var seeder = new RecordingDefaultTaxRates();
        var handler = CreateHandler(new InMemoryCompanyRepository(), seeder);

        await handler.HandleAsync(CreateCommand(chargesVat: false), TestContext.Current.CancellationToken);

        Assert.Empty(seeder.Calls);
    }

    [Fact]
    public async Task ASpanishCompanyWithVatAsksForTheSpanishRates()
    {
        var seeder = new RecordingDefaultTaxRates();
        var handler = CreateHandler(new InMemoryCompanyRepository(), seeder);

        await handler.HandleAsync(SpanishCommand(chargesVat: true), TestContext.Current.CancellationToken);

        Assert.Equal("ES", Assert.Single(seeder.Calls).Country);
    }

    [Fact]
    public async Task ASpanishCompanyWithoutVatDoesNotAsk()
    {
        var seeder = new RecordingDefaultTaxRates();
        var handler = CreateHandler(new InMemoryCompanyRepository(), seeder);

        await handler.HandleAsync(SpanishCommand(chargesVat: false), TestContext.Current.CancellationToken);

        Assert.Empty(seeder.Calls);
    }

    [Fact]
    public async Task ACompanyOfACountryWithoutDefaultsDoesNotAskForThem()
    {
        var seeder = new RecordingDefaultTaxRates();
        var handler = CreateHandler(new InMemoryCompanyRepository(), seeder);

        await handler.HandleAsync(
            CreateCommand(chargesVat: true) with
            {
                Country = "PT",
                DocumentType = "TAX_ID",
                CityId = null,
                CityName = "Lisboa",
            },
            TestContext.Current.CancellationToken);

        Assert.Empty(seeder.Calls);
    }

    [Fact]
    public async Task MovingAVatCompanyFromColombiaToSpainAsksForSpain()
    {
        var repository = new InMemoryCompanyRepository();
        var stored = Stored("CO", "NIT", BogotaId, null);
        repository.Add(stored);
        var seeder = new RecordingDefaultTaxRates();

        await UpdateHandler(repository, seeder).HandleAsync(
            new UpdateCompanyCommand(
                TenantId, stored.Id.Value, stored.Name, [], "B12345678", "ES", "NIF", null, "Madrid", null, null, null, stored.Version),
            TestContext.Current.CancellationToken);

        Assert.Equal("ES", Assert.Single(seeder.Calls).Country);
    }

    [Fact]
    public async Task MovingAVatCompanyFromSpainToColombiaAsksForColombia()
    {
        var repository = new InMemoryCompanyRepository();
        var stored = Stored("ES", "NIF", null, "Madrid");
        repository.Add(stored);
        var seeder = new RecordingDefaultTaxRates();

        await UpdateHandler(repository, seeder).HandleAsync(
            new UpdateCompanyCommand(
                TenantId, stored.Id.Value, stored.Name, [], "900.111.222-3", "CO", "NIT", BogotaId, null, null, null, null, stored.Version),
            TestContext.Current.CancellationToken);

        Assert.Equal("CO", Assert.Single(seeder.Calls).Country);
    }

    [Fact]
    public async Task AFailingSeedStillReturnsTheCompany()
    {
        var seeder = new RecordingDefaultTaxRates { Failure = new InvalidOperationException("catalog down") };
        var repository = new InMemoryCompanyRepository();
        var handler = CreateHandler(repository, seeder);

        var company = await handler.HandleAsync(CreateCommand(chargesVat: true), TestContext.Current.CancellationToken);

        Assert.Equal("Andes Logistica S.A.S.", company.Name);
        Assert.Single(seeder.Calls);
        Assert.Single(repository.Companies);
    }

    [Fact]
    public async Task TurningVatOnAsksForTheRates()
    {
        var repository = new InMemoryCompanyRepository();
        var stored = Company.Create(
            CompanyId.New(),
            TenantId,
            "Andes Logistica S.A.S.",
            [],
            "900.111.222-3",
            "CO",
            CompanyDocumentTypes.Parse("NIT"),
            BogotaId,
            null,
            new CompanyContactInfo(),
            DateTimeOffset.UnixEpoch,
            chargesVat: false);
        repository.Add(stored);
        var seeder = new RecordingDefaultTaxRates();
        var handler = UpdateHandler(repository, seeder);

        await handler.HandleAsync(
            new UpdateCompanyCommand(
                TenantId,
                stored.Id.Value,
                "Andes Logistica S.A.S.",
                [],
                "900.111.222-3",
                "CO",
                "NIT",
                BogotaId,
                null,
                null,
                null,
                null,
                stored.Version,
                ChargesVat: true),
            TestContext.Current.CancellationToken);

        var call = Assert.Single(seeder.Calls);
        Assert.Equal(TenantId, call.TenantId);
        Assert.Equal("CO", call.Country);
    }

    [Fact]
    public async Task AnUpdateThatAlreadyChargedVatDoesNotAskAgain()
    {
        var repository = new InMemoryCompanyRepository();
        var stored = Company.Create(
            CompanyId.New(),
            TenantId,
            "Andes Logistica S.A.S.",
            [],
            "900.111.222-3",
            "CO",
            CompanyDocumentTypes.Parse("NIT"),
            BogotaId,
            null,
            new CompanyContactInfo(),
            DateTimeOffset.UnixEpoch);
        repository.Add(stored);
        var seeder = new RecordingDefaultTaxRates();
        var handler = UpdateHandler(repository, seeder);

        await handler.HandleAsync(
            new UpdateCompanyCommand(
                TenantId,
                stored.Id.Value,
                "Andes Logistica S.A.S. renombrada",
                [],
                "900.111.222-3",
                "CO",
                "NIT",
                BogotaId,
                null,
                null,
                null,
                null,
                stored.Version),
            TestContext.Current.CancellationToken);

        Assert.Empty(seeder.Calls);
    }

    // Spec 2026-11-23: una region que existe pero es de otro pais se rechaza con 422, nunca se guarda.
    [Fact]
    public async Task RegionOfAnotherCountryIsRejected()
    {
        var repository = new InMemoryCompanyRepository();
        var handler = CreateHandler(repository, new RecordingDefaultTaxRates());

        var failure = await Assert.ThrowsAsync<CompaniesDomainException>(() => handler.HandleAsync(
            CreateCommand(chargesVat: null) with
            {
                Country = "ES",
                DocumentType = "NIF",
                CityId = null,
                CityName = "Madrid",
                RegionId = LisbonRegionId
            },
            TestContext.Current.CancellationToken));

        Assert.Equal("companies.company.region_invalid", failure.Code);
        Assert.Empty(repository.Companies);
    }

    [Fact]
    public async Task ARegionOfTheCompanyCountryIsStoredAndReturned()
    {
        var repository = new InMemoryCompanyRepository();
        var handler = CreateHandler(repository, new RecordingDefaultTaxRates());

        var company = await handler.HandleAsync(
            CreateCommand(chargesVat: null) with
            {
                Country = "ES",
                DocumentType = "NIF",
                CityId = null,
                CityName = "Madrid",
                RegionId = MadridRegionId
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(MadridRegionId, Assert.Single(repository.Companies).RegionId);
        Assert.Equal("Madrid", company.Region?.Name);
    }

    private static CreateCompanyCommand CreateCommand(bool? chargesVat) =>
        new(
            TenantId,
            "Andes Logistica S.A.S.",
            [],
            "900.111.222-3",
            "CO",
            "NIT",
            BogotaId,
            null,
            null,
            null,
            null,
            ChargesVat: chargesVat);

    private static CreateCompanyCommand SpanishCommand(bool chargesVat) =>
        CreateCommand(chargesVat) with
        {
            Country = "ES",
            DocumentType = "NIF",
            CityId = null,
            CityName = "Madrid",
        };

    private static Company Stored(string country, string documentType, Guid? cityId, string? cityName) =>
        Company.Create(
            CompanyId.New(),
            TenantId,
            "Andes Logistica S.A.S.",
            [],
            "900.111.222-3",
            country,
            CompanyDocumentTypes.Parse(documentType),
            cityId,
            cityName,
            new CompanyContactInfo(),
            DateTimeOffset.UnixEpoch);

    private static CreateCompanyHandler CreateHandler(InMemoryCompanyRepository repository, ICompanyDefaultTaxRates seeder) =>
        new(
            repository,
            new NoOpUnitOfWork(),
            new NoOpAuditPublisher(),
            new FixedGeographyLookup(),
            new ManagerContext(),
            new FixedClock(),
            new CreateCompanyValidator(),
            new EmptyTaxRateLookup(),
            seeder,
            NullLogger<CreateCompanyHandler>.Instance);

    private static UpdateCompanyHandler UpdateHandler(InMemoryCompanyRepository repository, ICompanyDefaultTaxRates seeder) =>
        new(
            repository,
            new NoOpUnitOfWork(),
            new NoOpAuditPublisher(),
            new FixedGeographyLookup(),
            new ManagerContext(),
            new FixedClock(),
            new UpdateCompanyValidator(),
            new EmptyTaxRateLookup(),
            seeder,
            NullLogger<UpdateCompanyHandler>.Instance);

    private sealed class RecordingDefaultTaxRates : ICompanyDefaultTaxRates
    {
        public List<(Guid TenantId, string Country, Guid? ActorId)> Calls { get; } = [];

        public Exception? Failure { get; init; }

        public Task EnsureDefaultVatAsync(
            Guid tenantId, string country, Guid? actorId, CancellationToken cancellationToken)
        {
            Calls.Add((tenantId, country, actorId));
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private sealed class NoOpAuditPublisher : ICompaniesAuditPublisher
    {
        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt)
        {
        }
    }

    private sealed class FixedGeographyLookup : ICompanyGeographyLookup
    {
        private static readonly CompanyCityRef Bogota =
            new(BogotaId, "11001", "Bogota", Guid.Parse("01900000-0000-7000-8000-0000000000d1"), "11", "Bogota D.C.");

        public Task<CompanyCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken) =>
            Task.FromResult<CompanyCityRef?>(cityId == BogotaId ? Bogota : null);

        public Task<IReadOnlyDictionary<Guid, CompanyRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CompanyRegionRef>>(
                new[]
                {
                    new CompanyRegionRef(MadridRegionId, "ES", "Madrid"),
                    new CompanyRegionRef(LisbonRegionId, "PT", "Lisboa")
                }.Where(region => regionIds.Contains(region.Id)).ToDictionary(region => region.Id));

        public Task<IReadOnlyDictionary<Guid, CompanyCityRef>> FindCitiesAsync(
            IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CompanyCityRef>>(
                cityIds.Where(id => id == BogotaId).ToDictionary(id => id, _ => Bogota));
    }

    private sealed class ManagerContext : IExecutionContext
    {
        public Guid SubjectId => CreateCompanyDefaultTaxRatesTests.SubjectId;

        public TenantId TenantId => new(CreateCompanyDefaultTaxRatesTests.TenantId);

        public bool HasPermission(string permission) => permission == CompaniesPermissions.CompanyManage;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class EmptyTaxRateLookup : ICompanyTaxRateLookup
    {
        public Task<IReadOnlyDictionary<Guid, CompanyTaxRateRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> taxRateIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CompanyTaxRateRef>>(new Dictionary<Guid, CompanyTaxRateRef>());
    }
}
