using BuildingBlocks.Application;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Catalog.UnitTests;

/// <summary>El valor de la unidad tributaria lo elige el backend, con el año del calendario del tenant.</summary>
public sealed class GetTaxRateOptionsHandlerTests
{
    private static readonly Guid TenantGuid = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Subject = Guid.Parse("01900000-0000-7000-8000-0000000000aa");
    private static readonly DateTimeOffset March2026 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    [Fact]
    public async Task CurrentYearValueIsMarkedCurrent()
    {
        var fixture = new Fixture(March2026, "CO");
        fixture.AddValue(2025, 47065m);
        fixture.AddValue(2026, 49799m);

        var colombia = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Equal(new TaxRateTaxUnitValueDto(2026, 49799m, IsCurrentYear: true), colombia.TaxUnitValue);
        Assert.Equal(TenantGuid, fixture.Clock.AskedFor);
    }

    [Fact]
    public async Task FallsBackToTheLatestEarlierYear()
    {
        var fixture = new Fixture(March2026, "CO");
        fixture.AddValue(2024, 47000m);
        fixture.AddValue(2025, 47065m);

        var colombia = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Equal(new TaxRateTaxUnitValueDto(2025, 47065m, IsCurrentYear: false), colombia.TaxUnitValue);
    }

    [Fact]
    public async Task OnlyAFutureYearIsNull()
    {
        var fixture = new Fixture(March2026, "CO");
        fixture.AddValue(2027, 52000m);

        var colombia = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Null(colombia.TaxUnitValue);
    }

    // 22:00 del 31-dic en Bogotá: en UTC ya es 2027.
    [Fact]
    public async Task UsesTheTenantCalendarNotUtc()
    {
        var fixture = new Fixture(new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero), "CO");
        fixture.AddValue(2026, 49799m);
        fixture.AddValue(2027, 52000m);

        var colombia = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Equal(new TaxRateTaxUnitValueDto(2026, 49799m, IsCurrentYear: true), colombia.TaxUnitValue);
    }

    [Fact]
    public async Task WithoutValuesIsNullAndTheCalendarIsNotRead()
    {
        var fixture = new Fixture(March2026, "CO");

        var colombia = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Null(colombia.TaxUnitValue);
        Assert.Equal(0, fixture.Clock.Calls);
    }

    [Fact]
    public async Task ACountryWithoutUnitIsNullAndNothingIsRead()
    {
        var fixture = new Fixture(March2026, "ES");
        fixture.AddValue(2026, 49799m);

        var spain = Assert.Single((await fixture.HandleAsync()).Countries);

        Assert.Equal("ES", spain.Country);
        Assert.Null(spain.TaxUnit);
        Assert.Null(spain.TaxUnitValue);
        Assert.Equal("EUR", spain.Currency);
        Assert.Equal(["IVA", "Retencion"], spain.Types.Select(type => type.Type));
        Assert.Equal(0, fixture.Values.ListCalls);
        Assert.Equal(0, fixture.Clock.Calls);
    }

    [Fact]
    public async Task BothCountriesComeInTableOrder()
    {
        var fixture = new Fixture(March2026, "ES", "CO");
        fixture.AddValue(2026, 49799m);

        var countries = (await fixture.HandleAsync()).Countries;

        Assert.Equal(["CO", "ES"], countries.Select(country => country.Country));
        Assert.Equal(49799m, countries[0].TaxUnitValue?.Value);
        Assert.Null(countries[1].TaxUnitValue);
    }

    [Fact]
    public async Task AnotherTenantIsDeniedBeforeReading()
    {
        var fixture = new Fixture(March2026, "CO");

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => fixture.HandleAsync(Guid.CreateVersion7()));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Equal(0, fixture.Countries.Calls);
        Assert.Equal(0, fixture.Values.ListCalls);
        Assert.Equal(0, fixture.Clock.Calls);
    }

    private sealed class Fixture(DateTimeOffset utcNow, params string[] companyCountries)
    {
        public FixedCountries Countries { get; } = new(companyCountries);

        public InMemoryTaxUnitValues Values { get; } = new();

        public FixedClock Clock { get; } = new(utcNow);

        public void AddValue(int year, decimal value) =>
            Values.Add(TaxUnitValue.Create("CO", year, value, Subject, utcNow, year));

        public Task<TaxRateOptionsDto> HandleAsync(Guid? tenantId = null) =>
            new GetTaxRateOptionsHandler(Countries, Values, Clock, new Context())
                .HandleAsync(new GetTaxRateOptionsQuery(tenantId ?? TenantGuid), TestContext.Current.CancellationToken);
    }

    private sealed class Context : IExecutionContext
    {
        public Guid SubjectId => Subject;

        public TenantId TenantId => new(TenantGuid);

        public bool HasPermission(string permission) => permission == CatalogPermissions.TaxRateRead;
    }

    private sealed class FixedCountries(IReadOnlyCollection<string> countries) : ITaxRateCountrySource
    {
        public int Calls { get; private set; }

        public Task<IReadOnlySet<string>> ListCompanyCountriesAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlySet<string>>(countries.ToHashSet(StringComparer.Ordinal));
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : ITenantClock
    {
        public int Calls { get; private set; }

        public Guid? AskedFor { get; private set; }

        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Calls++;
            AskedFor = tenantId;
            return Task.FromResult(new TenantCalendar(utcNow, Bogota));
        }
    }

    private sealed class InMemoryTaxUnitValues : ITaxUnitValueRepository
    {
        private readonly List<TaxUnitValue> _items = [];

        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<TaxUnitValue>> ListAsync(string? country, CancellationToken cancellationToken)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<TaxUnitValue>>(
                [.. _items.Where(item => country is null || item.Country == country)]);
        }

        public Task<TaxUnitValue?> FindAsync(string country, int year, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> AnyAsync(string country, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(TaxUnitValue value) => _items.Add(value);
    }
}
