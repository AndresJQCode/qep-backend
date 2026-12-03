using Modules.Catalog.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-03 miniaturas-pos-mayorista (R3): el adaptador de Catalog hacia el POS entrega, junto a <c>ImageUrl</c>, la
/// miniatura del **mismo** archivo, con la misma regla de tenant y disponibilidad. La portada de la tarjeta usa la de la portada;
/// la variante, la de su foto o, sin foto propia, la de la portada.
/// </summary>
public sealed class PosProductLookupThumbnailTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PosProductLookup Lookup(VariantWorld world, FakeProductImageLookup images) =>
        new(
            new FakeProductRepository(world.Product),
            new FakeOptionDefinitionRepository(world.Size),
            new FakeTaxRateRepository(),
            images,
            new FakeProductCategoryRepository(),
            new FakePriceListPricing());

    private static ProductImageRef Available(Guid fileId, string url, string? thumbnailUrl, Guid? tenantId = null) =>
        new(fileId, tenantId ?? TenantId, "image/png", true, url, thumbnailUrl);

    [Fact]
    public async Task TheGridCardCarriesTheThumbnailOfTheCoverAndEachVariantItsOwnOrTheCoverOne()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", "https://cdn.example.co/m-t.webp"));

        var (items, _) = await Lookup(world, images).SearchAsync(TenantId, null, null, 1, 40, Ct);

        var card = Assert.Single(items);
        Assert.Equal("https://cdn.example.co/main.png", card.ImageUrl);
        Assert.Equal("https://cdn.example.co/main-t.webp", card.ThumbnailUrl);
        var medium = card.Variants.Single(variant => variant.Code == "CAM-M");
        var large = card.Variants.Single(variant => variant.Code == "CAM-L");
        Assert.Equal("https://cdn.example.co/m-t.webp", medium.ThumbnailUrl);
        Assert.Equal("https://cdn.example.co/main-t.webp", large.ThumbnailUrl);
        Assert.Equal(1, images.Calls);
    }

    [Fact]
    public async Task TheScannerCarriesTheThumbnailOfTheSameFileAsTheImage()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", "https://cdn.example.co/m-t.webp"));
        var lookup = Lookup(world, images);

        var medium = await lookup.FindByCodeAsync(TenantId, "CAM-M", Ct);
        var large = await lookup.FindByCodeAsync(TenantId, "CAM-L", Ct);

        Assert.Equal(("https://cdn.example.co/m.png", "https://cdn.example.co/m-t.webp"), (medium!.ImageUrl, medium.ThumbnailUrl));
        Assert.Equal(("https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"), (large!.ImageUrl, large.ThumbnailUrl));
    }

    [Fact]
    public async Task FindManyCarriesTheThumbnailToo()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", "https://cdn.example.co/m-t.webp"));

        var found = await Lookup(world, images).FindManyAsync(TenantId, [world.Medium.Id.Value], Ct);

        Assert.Equal("https://cdn.example.co/m-t.webp", found[world.Medium.Id.Value].ThumbnailUrl);
    }

    // D-4 de miniaturas-producto: una foto propia sin miniatura no cae a la de la portada, que pintaría otra foto.
    [Fact]
    public async Task AnOwnPhotoWithoutThumbnailDoesNotFallBackToTheCoverThumbnail()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/main.png", "https://cdn.example.co/main-t.webp"),
            Available(world.MediumFileId, "https://cdn.example.co/m.png", thumbnailUrl: null));

        var medium = await Lookup(world, images).FindByCodeAsync(TenantId, "CAM-M", Ct);

        Assert.Equal("https://cdn.example.co/m.png", medium!.ImageUrl);
        Assert.Null(medium.ThumbnailUrl);
    }

    // La miniatura de un archivo ajeno o que no terminó de subirse no sale, igual que su imagen.
    [Fact]
    public async Task AThumbnailOfAnotherTenantOrNotAvailableIsNeverReturned()
    {
        var world = VariantWorld.Create(TenantId, Now);
        var images = new FakeProductImageLookup(
            Available(world.MainFileId, "https://cdn.example.co/other.png", "https://cdn.example.co/other-t.webp", Guid.CreateVersion7()),
            new ProductImageRef(
                world.MediumFileId, TenantId, "image/png", false, "https://cdn.example.co/pending.png", "https://cdn.example.co/pending-t.webp"));

        var (items, _) = await Lookup(world, images).SearchAsync(TenantId, null, null, 1, 40, Ct);

        var card = Assert.Single(items);
        Assert.Null(card.ThumbnailUrl);
        Assert.All(card.Variants, variant => Assert.Null(variant.ThumbnailUrl));
    }
}
