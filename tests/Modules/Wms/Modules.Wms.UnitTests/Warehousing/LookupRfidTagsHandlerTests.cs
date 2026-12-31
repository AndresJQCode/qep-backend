using BuildingBlocks.Application;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class LookupRfidTagsHandlerTests
{
    private const string First = "E28011700000021902C74370";
    private const string Second = "AAAA0001";
    private const string Unknown = "BBBB0002";

    private readonly RfidTagWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<RfidTagLookupDto> LookupAsync(params string[] epcs) =>
        new LookupRfidTagsHandler(_world, _world.Authorization(), _world, _world, new LookupRfidTagsValidator())
            .HandleAsync(LookupRfidTagsQuery.From(RfidTagWorld.Tenant, new LookupRfidTagsRequest(epcs)), Ct);

    [Fact]
    public async Task OnlyKnownTagsComeBackInTheOrderAsked()
    {
        var food = _world.Variant("Cuido X", "20 kg", "CX-20");
        var sand = _world.Variant("Arena Y", "5 kg", "AY-5");
        _world.Tag(First, food);
        _world.Tag(Second, sand);

        var result = await LookupAsync("aaaa0001", Unknown, First, Second);

        Assert.Equal(
            [new RfidTagDto(Second, sand, "Arena Y", "5 kg", "AY-5"), new RfidTagDto(First, food, "Cuido X", "20 kg", "CX-20")],
            result.Items);
        Assert.Equal(WmsPermissions.DocumentRead, _world.Permission);
    }

    [Fact]
    public async Task ATagOfAVariantGoneFromTheCatalogIsNotKnown()
    {
        _world.Tag(First, Guid.CreateVersion7());

        Assert.Empty((await LookupAsync(First)).Items);
    }

    [Fact]
    public async Task NothingKnownDoesNotAskTheCatalog()
    {
        Assert.Empty((await LookupAsync(Unknown)).Items);
        Assert.Equal(0, _world.CatalogReads);
    }

    [Fact]
    public async Task WithoutDocumentReadItIsDenied()
    {
        _world.Denied = true;

        await Assert.ThrowsAsync<RequestForbiddenException>(() => LookupAsync(First));
    }
}
