using BuildingBlocks.Application;
using FluentValidation;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-16: la lista y el detalle de las llamadas fallidas a cualquier Proveedor de facturación.</summary>
public sealed class InvoicingCallFailureQueriesTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private readonly FakeCallFailureRepository _repository = new();

    private static FakeProvider Provider(string key, string name, params string[] operations) =>
        new(key, name, new EventLog())
        {
            CallFailures = new InvoicingCallFailureProfile(operations, [new("X-Test-Key", "<TEST_KEY>")]),
        };

    private static readonly FakeProvider Alpha = Provider("alpha", "Proveedor alfa", "Send", "Read");
    private static readonly FakeProvider Beta = Provider("beta", "Proveedor beta", "Stamp");

    private static InvoicingCallFailure Failure(string providerKey) =>
        InvoicingCallFailure.Create(
            Tenant, providerKey, Guid.CreateVersion7(), "Send", "POST", "/x", 400, "http_400", null, "p-1", "curl SENTINEL", "body", null,
            null, new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero));

    private Task<InvoicingCallFailurePageDto> ListAsync(
        string? provider = null, string? operation = null, string? page = null, string? pageSize = null, Guid? route = null) =>
        new ListInvoicingCallFailuresHandler(
                new FakeExecutionContext(Tenant, InvoicingPermissions.CallsRead),
                FakeModules.AllEnabled(),
                new InvoicingAccess([], []),
                _repository,
                new ListInvoicingCallFailuresValidator(),
                [Alpha, Beta],
                new InvoiceDtoReader([Alpha, Beta], new InvoicingStoredCodes([])))
            .HandleAsync(
                new ListInvoicingCallFailuresQuery(route ?? Tenant, provider, operation, null, null, null, page, pageSize),
                CancellationToken.None);

    private Task<InvoicingCallFailureDetailDto> GetAsync(Guid id, string? provider = null) =>
        new GetInvoicingCallFailureHandler(
                new FakeExecutionContext(Tenant, InvoicingPermissions.CallsRead),
                FakeModules.AllEnabled(),
                new InvoicingAccess([], []),
                _repository,
                new InvoiceDtoReader([Alpha, Beta], new InvoicingStoredCodes([])))
            .HandleAsync(new GetInvoicingCallFailureQuery(Tenant, id, provider), CancellationToken.None);

    private async Task<string> RejectedFieldAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(action);
        Assert.Empty(_repository.Searches);
        return Assert.Single(error.Errors).PropertyName;
    }

    [Fact]
    public async Task AnotherTenantIsForbiddenBeforeAnyValidation()
    {
        var error = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ListAsync(operation: "nope", route: Guid.CreateVersion7()));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(_repository.Searches);
    }

    [Fact]
    public async Task AnUnknownProviderIsAValidationErrorOnProvider() =>
        Assert.Equal("provider", await RejectedFieldAsync(() => ListAsync(provider: "gamma")));

    [Fact]
    public async Task AnOperationNoProviderDeclaresIsAValidationErrorOnOperation() =>
        Assert.Equal("operation", await RejectedFieldAsync(() => ListAsync(operation: "nope")));

    [Fact]
    public async Task AnOperationOfAnotherProviderIsRejectedWhenTheProviderIsFiltered() =>
        Assert.Equal("operation", await RejectedFieldAsync(() => ListAsync(provider: "alpha", operation: "Stamp")));

    [Fact]
    public async Task TheFiltersAreMatchedWithoutCaseAndSearchedWithTheirDeclaredNames()
    {
        await ListAsync(provider: "ALPHA", operation: "send");

        var search = Assert.Single(_repository.Searches);
        Assert.Equal(("alpha", "Send"), (search.ProviderKey, search.Operation));
    }

    // Una página cuyo desplazamiento no cabe en un int se recorta, y un tamaño fuera de rango usa el permitido.
    [Theory]
    [InlineData("0", "0", 1, 25)]
    [InlineData("500", "101", 500, 100)]
    [InlineData("2147483647", "100", int.MaxValue / 100, 100)]
    public async Task ThePageIsClampedToTheAllowedRange(string page, string pageSize, int expectedPage, int expectedSize)
    {
        var result = await ListAsync(page: page, pageSize: pageSize);

        Assert.Equal((expectedPage, expectedSize), (result.Page, result.PageSize));
    }

    [Fact]
    public async Task EachRowNamesItsProviderAndAnUnregisteredOneByItsKey()
    {
        _repository.Rows.Add(Failure("alpha"));
        _repository.Rows.Add(Failure("legacy"));

        var page = await ListAsync();

        Assert.Equal(
            [new InvoicingProviderRefDto("alpha", "Proveedor alfa"), new InvoicingProviderRefDto("legacy", "legacy")],
            page.Items.Select(item => item.Provider));
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task TheDetailOfAnotherProvidersRowIsNotFoundWhenTheProviderIsGiven()
    {
        var row = Failure("alpha");
        _repository.Rows.Add(row);

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() => GetAsync(row.Id, "beta"));
        var detail = await GetAsync(row.Id);

        Assert.Equal("invoicing.call_failure.not_found", error.Code);
        Assert.Equal(("curl SENTINEL", "body"), (detail.RequestCurl, detail.ResponseBody));
        Assert.DoesNotContain("SENTINEL", detail.ToString(), StringComparison.Ordinal);
    }
}
