using System.Net;
using System.Net.Http.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Spec 2026-12-05: el icono de la app de la tienda (<c>StoreIcon</c>) con el motor real. Tiene que ser cuadrado y de al menos 512 px
/// (si no, 422 <c>storage.image.icon_dimensions</c> y cuarentena), y al completarse suma las variantes PNG de 192, 512 y 180 px que la
/// publicación copia al bucket público. El banner (<c>Store</c>) sigue igual.
/// </summary>
public sealed class StoreIconUploadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("png", 400, 400)]
    [InlineData("jpeg", 800, 600)]
    public async Task AnIconThatIsNotASquareOfAtLeast512IsQuarantined(string format, int width, int height)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var (name, mimeType, content) = format == "png"
            ? ("icono.png", "image/png", await PngAsync(width, height))
            : ("icono.jpg", "image/jpeg", Jpeg(width, height));
        var uploaded = await UploadAsync(client, factory, "StoreIcon", name, mimeType, content);

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(Ct);
        Assert.Equal("storage.image.icon_dimensions", problem?.Code);
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        Assert.Equal(("Quarantined", "StoreIcon", 0L), (row.Status, row.OwnerType, row.VariantCount));
    }

    [Fact]
    public async Task ASquareIconGetsItsThreePngVariantsAndPublishesThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Remove("X-Permissions");
        client.DefaultRequestHeaders.Add("X-Permissions", "storage.file.upload,storage.file.read,storage.file.publish");
        var uploaded = await UploadAsync(client, factory, "StoreIcon", "icono.png", "image/png", await PngAsync(1200, 1200));

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<FilePayload>(Ct);
        Assert.NotNull(file);
        Assert.Equal(("Available", "image/webp", "icono.webp"), (file.Status, file.MimeType, file.Name));
        Assert.Equal(["icon-180", "icon-192", "icon-512", "thumbnail"], file.Variants.Select(variant => variant.Name).Order());
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        var processed = Image.Identify(factory.ObjectStorage.Read(row.StorageKey));
        Assert.Equal((1024, 1024), (processed.Width, processed.Height));
        var variantKeys = await VariantKeysAsync(database.GetConnectionString(), uploaded.FileId);
        foreach (var (name, side) in new[] { ("icon-192", 192), ("icon-512", 512), ("icon-180", 180) })
        {
            var key = Assert.Single(variantKeys, candidate => candidate.EndsWith($"/variants/{name}.png", StringComparison.Ordinal));
            var bytes = factory.ObjectStorage.Read(key);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes[..4]);
            var info = Image.Identify(bytes);
            Assert.Equal((side, side), (info.Width, info.Height));
        }

        using var published = await client.PutAsync($"{FilesUrl}/{uploaded.FileId}/publication", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var publicKey = (await ReadFileAsync(database.GetConnectionString(), uploaded.FileId)).PublicStorageKey;
        Assert.NotNull(publicKey);
        var folder = publicKey[..publicKey.LastIndexOf('/')];
        foreach (var name in new[] { "icon-192", "icon-512", "icon-180" })
        {
            Assert.True(factory.PublicObjectStorage.Exists($"{folder}/variants/{name}.png"), $"falta {name} en el bucket público");
        }
    }

    // Sin regresión: el banner sigue con su perfil (WebP de 2400 px) y sólo la miniatura.
    [Fact]
    public async Task TheBannerKeepsItsProfileAndOnlyTheThumbnail()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var uploaded = await UploadAsync(client, factory, "Store", "banner.png", "image/png", await PngAsync(3000, 1500));

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<FilePayload>(Ct);
        Assert.Equal("thumbnail", Assert.Single(file!.Variants).Name);
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        var info = Image.Identify(factory.ObjectStorage.Read(row.StorageKey));
        Assert.Equal((2400, 1200), (info.Width, info.Height));
        Assert.Equal("image/webp", file.MimeType);
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var image = new Image<Rgb24>(width, height, new Rgb24(30, 120, 200));
        using var output = new MemoryStream();
        image.Save(output, new JpegEncoder { Quality = 90 });
        return output.ToArray();
    }
}
