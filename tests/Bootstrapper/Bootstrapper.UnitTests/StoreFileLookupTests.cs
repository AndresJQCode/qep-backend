using Modules.Storage.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-05: qué archivo puede ser el icono de la app de una tienda y cada versión de su banner (escritorio y celular). La regla
/// vive en el adaptador: un solo null para «no existe», «es de otro tenant» y «no sirve».
/// </summary>
public sealed class StoreFileLookupTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APublishedIconWithItsThreeVariantsResolvesToItsUrls()
    {
        var icon = Icon();
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(icon), new RecordingPublicObjectStorage());

        var found = await lookup.FindPublicIconAsync(TenantId, icon.Id.Value, Ct);

        var folder = $"{RecordingPublicObjectStorage.BaseUrl}/tenants/{TenantId:N}/media/{icon.Id.Value:N}";
        Assert.NotNull(found);
        Assert.Equal($"{folder}/original.webp", found.ImageUrl);
        Assert.Equal($"{folder}/variants/icon-192.png", found.Url192);
        Assert.Equal($"{folder}/variants/icon-512.png", found.Url512);
        Assert.Equal($"{folder}/variants/icon-180.png", found.Url180);
    }

    [Fact]
    public async Task AnIconOfAnotherTenantIsNull()
    {
        var icon = Icon();
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(icon), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindPublicIconAsync(Guid.CreateVersion7(), icon.Id.Value, Ct));
    }

    // Un banner publicado no es un icono, aunque tenga las variantes; y un icono no es un banner.
    [Fact]
    public async Task ABannerIsNotAnIconAndAnIconIsNotABanner()
    {
        var banner = Icon(FileOwnerType.Store);
        var icon = Icon();
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(banner, icon), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindPublicIconAsync(TenantId, banner.Id.Value, Ct));
        Assert.Null(await lookup.FindDesktopBannerAsync(TenantId, icon.Id.Value, Ct));
        Assert.Null(await lookup.FindMobileBannerAsync(TenantId, icon.Id.Value, Ct));
    }

    // Spec 2026-12-05 (banner de escritorio y de celular): cada versión exige su dueño. Escritorio es Store y celular StoreMobileBanner.
    [Fact]
    public async Task EachBannerVersionResolvesOnlyWithItsOwner()
    {
        var desktop = Icon(FileOwnerType.Store);
        var mobile = Icon(FileOwnerType.StoreMobileBanner);
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(desktop, mobile), new RecordingPublicObjectStorage());

        Assert.Equal(
            $"{RecordingPublicObjectStorage.BaseUrl}/tenants/{TenantId:N}/media/{desktop.Id.Value:N}/original.webp",
            await lookup.FindDesktopBannerAsync(TenantId, desktop.Id.Value, Ct));
        Assert.Equal(
            $"{RecordingPublicObjectStorage.BaseUrl}/tenants/{TenantId:N}/media/{mobile.Id.Value:N}/original.webp",
            await lookup.FindMobileBannerAsync(TenantId, mobile.Id.Value, Ct));
        Assert.Null(await lookup.FindDesktopBannerAsync(TenantId, mobile.Id.Value, Ct));
        Assert.Null(await lookup.FindMobileBannerAsync(TenantId, desktop.Id.Value, Ct));
    }

    [Fact]
    public async Task ABannerOfAnotherTenantOrUnpublishedIsNull()
    {
        var desktop = Icon(FileOwnerType.Store);
        var mobile = Icon(FileOwnerType.StoreMobileBanner);
        var unpublishedMobile = Icon(FileOwnerType.StoreMobileBanner, publish: false);
        var lookup = new StoreFileLookup(
            new InMemoryFileResourceRepository(desktop, mobile, unpublishedMobile), new RecordingPublicObjectStorage());
        var otherTenant = Guid.CreateVersion7();

        Assert.Null(await lookup.FindDesktopBannerAsync(otherTenant, desktop.Id.Value, Ct));
        Assert.Null(await lookup.FindMobileBannerAsync(otherTenant, mobile.Id.Value, Ct));
        Assert.Null(await lookup.FindMobileBannerAsync(TenantId, unpublishedMobile.Id.Value, Ct));
    }

    [Fact]
    public async Task AnUnpublishedDesktopBannerIsNull()
    {
        var desktop = Icon(FileOwnerType.Store, publish: false);
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(desktop), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindDesktopBannerAsync(TenantId, desktop.Id.Value, Ct));
    }

    // Un banner de celular cuyo archivo no es PNG, JPEG ni WebP no se sirve (el dominio ya impide publicar un MIME que no sea image/*, así que se prueba con image/gif).
    [Fact]
    public async Task AMobileBannerWithAnUnservableImageTypeIsNull()
    {
        var mobile = Icon(FileOwnerType.StoreMobileBanner, mimeType: "image/gif");
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(mobile), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindMobileBannerAsync(TenantId, mobile.Id.Value, Ct));
    }

    [Fact]
    public async Task AnUnpublishedIconIsNull()
    {
        var icon = Icon(publish: false);
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(icon), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindPublicIconAsync(TenantId, icon.Id.Value, Ct));
    }

    [Theory]
    [InlineData("icon-192")]
    [InlineData("icon-512")]
    [InlineData("icon-180")]
    public async Task AnIconMissingAVariantIsNull(string missing)
    {
        var icon = Icon(skipVariant: missing);
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(icon), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindPublicIconAsync(TenantId, icon.Id.Value, Ct));
    }

    [Fact]
    public async Task AnUnknownIdIsNull()
    {
        var lookup = new StoreFileLookup(new InMemoryFileResourceRepository(), new RecordingPublicObjectStorage());

        Assert.Null(await lookup.FindPublicIconAsync(TenantId, Guid.CreateVersion7(), Ct));
    }

    private static FileResource Icon(
        FileOwnerType ownerType = FileOwnerType.StoreIcon, bool publish = true, string? skipVariant = null,
        string mimeType = "image/webp")
    {
        var id = FileResourceId.New();
        var icon = FileResource.CreatePendingUpload(
            id, TenantId, TenantId, ownerType, "icono.webp", mimeType, 1024, $"staging/{Guid.CreateVersion7():N}", Now);
        icon.CompleteUpload("checksum", 1024, Now);
        icon.AddVariant("thumbnail", $"files/{id.Value:N}/variants/thumbnail.webp", "image/webp", 320, 320, 4096);
        foreach (var (name, side) in new[] { ("icon-192", 192), ("icon-512", 512), ("icon-180", 180) })
        {
            if (name != skipVariant)
            {
                icon.AddVariant(name, $"files/{id.Value:N}/variants/{name}.png", "image/png", side, side, 2048);
            }
        }

        icon.MarkClean(Now);
        if (publish)
        {
            icon.Publish($"tenants/{TenantId:N}/media/{id.Value:N}/original.webp", Now);
        }

        return icon;
    }
}
