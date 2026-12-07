using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests;

/// <summary>G-2 (búsqueda de variantes del WMS) y G-1 (listado paginado de perfiles): lo que decide el handler. La búsqueda en sí
/// (nombre, código, barcode exacto, inactivas) es SQL de Bootstrapper y la prueba la integración.</summary>
public sealed class VariantSearchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Unprofiled = Guid.Parse("88888888-8888-8888-8888-888888888888");

    private static WmsVariantSnapshot Snapshot(Guid id, string code, string? barcode = null) =>
        new(id, Guid.CreateVersion7(), "Café", "Única", code, barcode, [12], true);

    private static SearchWmsVariantsHandler Search(TaskWorld world) =>
        new(world.Context(), world.Authorization, world.Catalog(), world.Profiles(), new SearchWmsVariantsValidator());

    private static ListVariantProfilesHandler Profiles(TaskWorld world) =>
        new(
            world.Context(), world.Authorization, TaskWorld.Provisioner(), world.Catalog(), world.Profiles(), world.StockProbe(),
            world.Clock(), new ListVariantProfilesValidator());

    [Fact]
    public async Task SearchReturnsTheActiveVariantsWithTheBaseUomOfTheirProfile()
    {
        var world = new TaskWorld();
        world.CatalogHits.AddRange([Snapshot(TaskWorld.Variant, "V1", "7701"), Snapshot(Unprofiled, "V2")]);

        var page = await Search(world).HandleAsync(new SearchWmsVariantsQuery(TaskWorld.Tenant, " caf ", 2, 25), Ct);

        Assert.Equal(("caf", true, (IReadOnlyCollection<Guid>?)null, 2, 25), world.CatalogSearches.Single());
        Assert.Equal((2, 25, 2), (page.Page, page.PageSize, page.TotalCount));
        Assert.Equal(("V1", "7701", "UND"), (page.Items[0].Code, page.Items[0].Barcode, page.Items[0].BaseUom));
        Assert.Equal(("V2", WmsDefaults.BaseUom), (page.Items[1].Code, page.Items[1].BaseUom));
        Assert.Equal(1, world.ProfileReads);
    }

    [Fact]
    public async Task SearchNormalizesThePagingAndAnEmptyTermMeansEverything()
    {
        var world = new TaskWorld();

        await Search(world).HandleAsync(new SearchWmsVariantsQuery(TaskWorld.Tenant, "   ", 0, 5000), Ct);

        Assert.Equal(((string?)null, true, (IReadOnlyCollection<Guid>?)null, 1, WmsPaging.MaxPageSize), world.CatalogSearches.Single());
    }

    [Fact]
    public async Task SearchNeedsDocumentRead()
    {
        var world = new TaskWorld();
        world.Permissions.Remove(WmsPermissions.DocumentRead);

        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Search(world).HandleAsync(new SearchWmsVariantsQuery(TaskWorld.Tenant, null, 1, 50), Ct));
        Assert.Empty(world.CatalogSearches);
    }

    [Fact]
    public async Task ProfilesListEveryVariantIncludingInactiveOnesAndDefaultTheUnsavedOnes()
    {
        var world = new TaskWorld();
        world.CatalogHits.AddRange([Snapshot(TaskWorld.Variant, "V1"), Snapshot(Unprofiled, "V2")]);

        var page = await Profiles(world).HandleAsync(new ListVariantProfilesQuery(TaskWorld.Tenant, null, 1, 50), Ct);

        Assert.Equal(((string?)null, false, (IReadOnlyCollection<Guid>?)null, 1, 50), world.CatalogSearches.Single());
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(["V1", "V2"], page.Items.Select(item => item.VariantCode));
        Assert.Equal(0, page.Items[1].Version);
        Assert.Equal(WmsDefaults.BaseUom, page.Items[1].BaseUom);
        Assert.Equal(1, world.StockProbeReads);
    }

    [Fact]
    public async Task SearchAndTheProfilesListDoNotRestrictTheVariants()
    {
        var world = new TaskWorld();

        await Search(world).HandleAsync(new SearchWmsVariantsQuery(TaskWorld.Tenant, null, 1, 50), Ct);
        await Profiles(world).HandleAsync(new ListVariantProfilesQuery(TaskWorld.Tenant, null, 1, 50), Ct);

        Assert.Equal(2, world.CatalogSearches.Count);
        Assert.All(world.CatalogSearches, search => Assert.Null(search.OnlyVariantIds));
    }

    [Fact]
    public async Task ProfilesNeedDocumentRead()
    {
        var world = new TaskWorld();
        world.Permissions.Remove(WmsPermissions.DocumentRead);

        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => Profiles(world).HandleAsync(new ListVariantProfilesQuery(TaskWorld.Tenant, null, 1, 50), Ct));
    }
}
