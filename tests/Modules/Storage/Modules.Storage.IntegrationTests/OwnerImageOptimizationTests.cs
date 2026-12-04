using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using static Modules.Storage.IntegrationTests.PaymentProofStorageHarness;

namespace Modules.Storage.IntegrationTests;

/// <summary>
/// Spec 2026-12-03, R1: la imagen de un dueño con perfil se optimiza al completar la subida, después del antivirus y antes de la
/// miniatura, con el motor real. Hacia afuera cambian el tipo, el nombre, el tamaño y la extensión de la URL pública.
/// </summary>
public sealed class OwnerImageOptimizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Un JPEG de producto queda en WebP, con nombre .webp, miniatura y URL pública .webp.
    [Fact]
    public async Task AProductJpegBecomesWebpWithItsThumbnailAndAWebpPublicUrl()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Remove("X-Permissions");
        client.DefaultRequestHeaders.Add("X-Permissions", "storage.file.upload,storage.file.read,storage.file.publish");
        var uploaded = await UploadAsync(client, factory, "Product", "foto.jpg", "image/jpeg", Jpeg(2400, 1800));

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<FilePayload>(Ct);
        Assert.NotNull(file);
        Assert.Equal(("Available", "image/webp", "foto.webp"), (file.Status, file.MimeType, file.Name));
        Assert.Equal("thumbnail", Assert.Single(file.Variants).Name);
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        var stored = factory.ObjectStorage.Read(row.StorageKey);
        Assert.Equal("WEBP"u8.ToArray(), stored[8..12]);
        Assert.Equal((1600, 1200), (Image.Identify(stored).Width, Image.Identify(stored).Height));
        Assert.Equal(stored.LongLength, file.SizeBytes);

        using var published = await client.PutAsync($"{FilesUrl}/{uploaded.FileId}/publication", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var publication = await published.Content.ReadFromJsonAsync<PublishedPayload>(Ct);
        Assert.NotNull(publication?.PublicUrl);
        Assert.EndsWith("/original.webp", publication.PublicUrl, StringComparison.Ordinal);
    }

    // WebP guarda transparencia: un PNG transparente de producto sale en WebP y sus píxeles transparentes lo siguen siendo.
    [Fact]
    public async Task ATransparentProductPngBecomesWebpAndKeepsItsTransparency()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var uploaded = await UploadAsync(client, factory, "Product", "logo.png", "image/png", await TransparentPngAsync());

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<FilePayload>(Ct);
        Assert.Equal(("image/webp", "logo.webp"), (file?.MimeType, file?.Name));
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        using var decoded = Image.Load<Rgba32>(factory.ObjectStorage.Read(row.StorageKey));
        Assert.Equal(0, decoded[10, 10].A);
        Assert.Equal(255, decoded[800, 600].A);
        Assert.Equal((1600, 1200), (decoded.Width, decoded.Height));
    }

    // Un dueño sin perfil (la biblioteca genérica, User) queda intacto: mismo tipo, mismo nombre, mismos bytes.
    [Fact]
    public async Task AnImageOfAnOwnerWithoutProfileIsLeftIntact()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var original = Jpeg(2400, 1800);
        var uploaded = await UploadAsync(client, factory, "User", "foto.jpg", "image/jpeg", original);

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<FilePayload>(Ct);
        Assert.Equal(("image/jpeg", "foto.jpg", (long)original.Length), (file?.MimeType, file?.Name, file?.SizeBytes));
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        Assert.Equal(original, factory.ObjectStorage.Read(row.StorageKey));
    }

    // La subida de sistema (Shopify, mayorista) pasa por el mismo núcleo y también se optimiza.
    [Fact]
    public async Task ASystemProductUploadIsOptimizedToo()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IStorageSystemUploads>().StoreAsync(
            TenantId, FileOwnerType.Product, Guid.CreateVersion7(), "foto.jpg", "image/jpeg", Jpeg(2400, 1800), 10 * 1024 * 1024, Ct);

        Assert.Equal(SystemUploadOutcome.Available, stored.Outcome);
        var row = await ReadFileAsync(database.GetConnectionString(), stored.FileId);
        Assert.Equal(("image/webp", "foto.webp", 1L), (row.MimeType, row.Name, row.VariantCount));
        Assert.Equal("WEBP"u8.ToArray(), factory.ObjectStorage.Read(row.StorageKey)[8..12]);
    }

    // Una imagen de producto ilegible queda en cuarentena con el código de hoy.
    [Fact]
    public async Task AnUnreadableProductImageIsQuarantined()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new StorageApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        byte[] corrupt = [0xFF, 0xD8, 0xFF, 0xE0, .. "not really a jpeg"u8.ToArray()];
        var uploaded = await UploadAsync(client, factory, "Product", "foto.jpg", "image/jpeg", corrupt);

        using var response = await CompleteAsync(client, uploaded.FileId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(Ct);
        Assert.Equal("storage.image.invalid", problem?.Code);
        var row = await ReadFileAsync(database.GetConnectionString(), uploaded.FileId);
        Assert.Equal(("Quarantined", "image/jpeg", "foto.jpg"), (row.Status, row.MimeType, row.Name));
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image[x, y] = new Rgb24((byte)(x / 10), (byte)(y / 8), (byte)((x + y) / 20));
            }
        }

        using var output = new MemoryStream();
        image.Save(output, new JpegEncoder { Quality = 92 });
        return output.ToArray();
    }

    // 2000×1500, transparente en el borde y opaco en el centro. Pasa de 1600 px para que se recodifique: un PNG casi vacío pesa
    // menos que su WebP, y «nunca empeora» lo conservaría.
    private static async Task<byte[]> TransparentPngAsync()
    {
        using var image = new Image<Rgba32>(2000, 1500, new Rgba32(0, 0, 0, 0));
        for (var y = 500; y < 1000; y++)
        {
            for (var x = 650; x < 1350; x++)
            {
                image[x, y] = new Rgba32(220, 40, 40, 255);
            }
        }

        await using var output = new MemoryStream();
        await image.SaveAsPngAsync(output, Ct);
        return output.ToArray();
    }

    private sealed record PublishedPayload(string? PublicUrl);
}
