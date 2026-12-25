using Modules.Storage.Application;

namespace Modules.Storage.UnitTests;

/// <summary>Tarjeta 808: la página que responde la lista de archivos. Una enorme desbordaba el salto, así que se acota.</summary>
public sealed class ListFilesHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 7)]
    [InlineData(21474837, 21474836)]
    [InlineData(2147483647, 21474836)]
    public async Task ThePageStaysInRange(int requested, int expected)
    {
        var handler = new ListFilesHandler(
            new InMemoryFileResourceRepository(),
            FixedTenantModules.Simulated,
            new FixedPublicObjectStorage(),
            new AllowAllExecutionContext(TenantId));

        var page = await handler.HandleAsync(
            new ListFilesQuery(TenantId, null, null, null, null, null, null, requested, 0),
            TestContext.Current.CancellationToken);

        Assert.Equal((expected, 20), (page.Page, page.PageSize));
    }
}
