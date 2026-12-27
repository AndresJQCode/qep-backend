using Modules.Customers.Application;

namespace Modules.Customers.UnitTests;

/// <summary>Spec 844: cómo se traducen los filtros que llegan del query a lo que ve el repositorio, en un solo lugar para la lista y
/// la exportación.</summary>
public sealed class CustomerListingTests
{
    private static readonly Guid Department = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly Guid FirstCity = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid SecondCity = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid OutsideCity = Guid.Parse("01900000-0000-7000-8000-0000000000e3");

    /// <summary>El catálogo de geografía es de otro módulo: el doble sólo contesta qué ciudades tiene el departamento.</summary>
    private sealed class DepartmentGeography : ICustomerGeographyLookup
    {
        public Task<IReadOnlyCollection<Guid>> ListCityIdsByDepartmentsAsync(
            IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>(departmentIds.Contains(Department) ? [FirstCity, SecondCity] : []);

        public Task<CustomerCityRef?> FindCityAsync(Guid cityId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public bool HasRegionCatalog(string country) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, CustomerRegionRef>> FindRegionsAsync(
            IReadOnlyCollection<Guid> regionIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, CustomerCityRef>> FindCitiesAsync(
            IReadOnlyCollection<Guid> cityIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomerCityRef?> FindCityByNameAsync(string departmentName, string cityName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentDto>> ListDepartmentsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerDepartmentWithCitiesDto>> ListDepartmentsWithCitiesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static CustomerListFilter Filter(
        Guid[]? departmentIds = null, Guid[]? cityIds = null, string? isComplete = null, string? contacts = null,
        Guid[]? tagIds = null) =>
        new(
            Search: null, Name: null, IdentificationNumber: null, Cuc: null, Phone: null,
            DepartmentIds: departmentIds, CityIds: cityIds, IsComplete: isComplete, Contacts: contacts, TagIds: tagIds);

    private static Task<CustomerListCriteria> ResolveAsync(CustomerListFilter filter) =>
        CustomerListing.ResolveAsync(filter, new DepartmentGeography(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task DepartmentsBecomeTheirCitiesAndNarrowTheChosenCities()
    {
        var narrowed = await ResolveAsync(Filter(departmentIds: [Department], cityIds: [SecondCity, OutsideCity]));
        var disjoint = await ResolveAsync(Filter(departmentIds: [Department], cityIds: [OutsideCity]));
        var unfiltered = await ResolveAsync(Filter());

        Assert.Equal([SecondCity], narrowed.CityIds);
        Assert.NotNull(disjoint.CityIds);
        Assert.Empty(disjoint.CityIds);
        Assert.Null(unfiltered.CityIds);
    }

    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData(null, null)]
    public async Task CompletenessIsReadFromItsText(string? text, bool? expected)
    {
        var criteria = await ResolveAsync(Filter(isComplete: text));

        Assert.Equal(expected, criteria.IsComplete);
    }

    [Fact]
    public async Task AnEmptyTagListDoesNotFilter()
    {
        Guid[] tags = [Guid.Parse("01900000-0000-7000-8000-0000000000f1"), Guid.Parse("01900000-0000-7000-8000-0000000000f2")];

        var empty = await ResolveAsync(Filter(tagIds: []));
        var chosen = await ResolveAsync(Filter(tagIds: tags));

        Assert.Null(empty.TagIds);
        Assert.Equal(tags, chosen.TagIds);
    }

    [Fact]
    public async Task AnUnknownCompletenessOrContactsFailsOnItsOwnKey()
    {
        var result = await new CustomerListFilterValidator().ValidateAsync(
            Filter(isComplete: "yes", contacts: "all"), TestContext.Current.CancellationToken);

        Assert.Equal(["IsComplete", "Contacts"], result.Errors.Select(error => error.PropertyName));
    }
}
