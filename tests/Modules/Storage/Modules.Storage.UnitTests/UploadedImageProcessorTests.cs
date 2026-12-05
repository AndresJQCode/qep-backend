using BuildingBlocks.Infrastructure.Imaging;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace Modules.Storage.UnitTests;

/// <summary>
/// La imagen de un dueño con perfil al completar la subida (spec 2026-12-03, R1). Las primeras pruebas son las del comprobante de
/// pago (spec 2026-09-16, D7): lado mayor de hasta 2000 px, sin agrandar, WebP con pérdida y calidad 80, y sin EXIF, ICC ni XMP; una
/// imagen corrupta se rechaza con el mismo código que usa la miniatura. Las demás, el perfil de cada dueño.
/// </summary>
public sealed class UploadedImageProcessorTests
{
    private readonly UploadedImageProcessor _processor = new(new ImageSharpImageOptimizer());

    [Theory]
    [InlineData(3000, 1500, 2000, 1000)]
    [InlineData(1500, 3000, 1000, 2000)]
    public async Task ALargeImageIsReducedToALongSideOf2000(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var processed = await _processor.ProcessAsync(FileOwnerType.PaymentProof,
            await PngAsync(width, height), TestContext.Current.CancellationToken);

        var info = Image.Identify(processed.Content);
        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedHeight, info.Height);
        Assert.Equal(expectedWidth, processed.Width);
        Assert.Equal(expectedHeight, processed.Height);
    }

    // D7: sin agrandar. ResizeMode.Max de ImageSharp sí agrandaría esta imagen.
    [Fact]
    public async Task ASmallImageIsNotEnlarged()
    {
        var processed = await _processor.ProcessAsync(FileOwnerType.PaymentProof,
            await PngAsync(800, 600), TestContext.Current.CancellationToken);

        var info = Image.Identify(processed.Content);
        Assert.Equal(800, info.Width);
        Assert.Equal(600, info.Height);
    }

    // D7: el resultado es exactamente la codificación WebP con pérdida y calidad 80 de la misma
    // imagen, y no la de calidad 100. La imagen es ruidosa para que las dos calidades difieran.
    [Fact]
    public async Task TheResultIsLossyWebpAtQuality80()
    {
        var source = await PngAsync(640, 480, noisy: true);

        var processed = await _processor.ProcessAsync(FileOwnerType.PaymentProof, source, TestContext.Current.CancellationToken);

        Assert.Equal("image/webp", processed.MimeType);
        Assert.Equal(".webp", processed.Extension);
        Assert.Equal("RIFF"u8.ToArray(), processed.Content[..4]);
        Assert.Equal("WEBP"u8.ToArray(), processed.Content[8..12]);
        Assert.Equal(await EncodeAsync(source, quality: 80), processed.Content);
        Assert.NotEqual(await EncodeAsync(source, quality: 100), processed.Content);
    }

    // Una foto de celular trae la ubicación en el EXIF, y el comprobante termina en un bucket público
    // (D3): el WebP sale sin EXIF, ICC ni XMP. La fuente sólo lleva EXIF con GPS, porque armar a mano
    // un perfil ICC válido es frágil; el resultado se revisa igual para los tres.
    [Fact]
    public async Task TheResultCarriesNoExifIccOrXmpProfile()
    {
        var source = await JpegWithGpsAsync();
        // Sin esto la prueba pasaría en falso si el JPEG no guardara el EXIF.
        Assert.NotNull(Image.Identify(source).Metadata.ExifProfile);

        var processed = await _processor.ProcessAsync(FileOwnerType.PaymentProof, source, TestContext.Current.CancellationToken);

        var metadata = Image.Identify(processed.Content).Metadata;
        Assert.Null(metadata.ExifProfile);
        Assert.Null(metadata.IccProfile);
        Assert.Null(metadata.XmpProfile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACorruptImageIsRejectedAsInvalid(bool withPngSignature)
    {
        byte[] corrupt = withPngSignature
            ? [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. "not really a png"u8.ToArray()]
            : "not an image at all"u8.ToArray();

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            _processor.ProcessAsync(FileOwnerType.PaymentProof, corrupt, TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    // TIFF concentra los vectores de los avisos de ImageSharp 3.1.12 que el contenido subido puede
    // alcanzar: un TIFF válido, aunque llegue con MIME de imagen, tiene que fallar como inválida.
    [Fact]
    public async Task AValidTiffIsRejectedAsInvalid()
    {
        using var image = new Image<Rgba32>(16, 16, Color.CornflowerBlue);
        await using var tiff = new MemoryStream();
        await image.SaveAsTiffAsync(tiff, TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            _processor.ProcessAsync(FileOwnerType.PaymentProof, tiff.ToArray(), TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    // Semilla 232: firma FF D8 FF con bytes dañados que ImageSharp 3.1.12 decodifica con NullReferenceException
    // (mismo hallazgo que el compresor de Mensajería). Tiene que ser imagen inválida, no un 500.
    [Theory]
    [InlineData(232)]
    public async Task ACorruptJpegWithSeededBytesIsRejectedAsInvalid(int seed)
    {
        var bytes = new byte[2048];
        new Random(seed).NextBytes(bytes);
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            _processor.ProcessAsync(FileOwnerType.PaymentProof, bytes, TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    // D1: un PDF queda tal cual; sólo las imágenes se procesan.
    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("IMAGE/PNG", true)]
    [InlineData("image/webp", true)]
    [InlineData("application/pdf", false)]
    [InlineData("image/svg+xml", false)]
    public void SupportsOnlyTheProofImageTypes(string mimeType, bool expected)
    {
        Assert.Equal(expected, _processor.Supports(FileOwnerType.PaymentProof, mimeType));
    }

    // Spec 2026-12-03, R1: los dueños con perfil en la tabla de R0. ChatbotMedia también tiene perfil, pero lo comprime Mensajería
    // por su propio puerto (el tope de 5 MB de Meta), así que este procesador no lo toma.
    [Theory]
    [InlineData(FileOwnerType.PaymentProof, true)]
    [InlineData(FileOwnerType.Product, true)]
    [InlineData(FileOwnerType.Store, true)]
    [InlineData(FileOwnerType.StoreIcon, true)]
    [InlineData(FileOwnerType.StoreMobileBanner, true)]
    [InlineData(FileOwnerType.Tenant, true)]
    [InlineData(FileOwnerType.MessageTemplate, true)]
    [InlineData(FileOwnerType.ChatbotMedia, false)]
    [InlineData(FileOwnerType.SupportTicket, false)]
    [InlineData(FileOwnerType.WmsEvidence, false)]
    [InlineData(FileOwnerType.User, false)]
    [InlineData(FileOwnerType.Entity, false)]
    [InlineData(FileOwnerType.HrDocument, false)]
    public void SupportsOnlyTheOwnersWithAProfile(FileOwnerType ownerType, bool expected)
    {
        Assert.Equal(expected, _processor.Supports(ownerType, "image/jpeg"));
    }

    // Todo dueño que este procesador toma tiene que poder quedar en el recurso: si no, el reemplazo lanzaría invalid_state.
    [Fact]
    public void EveryOwnerItProcessesCanTakeItsProcessedImage()
    {
        foreach (var ownerType in Enum.GetValues<FileOwnerType>().Where(owner => _processor.Supports(owner, "image/png")))
        {
            Assert.True(ProcessedImageOwners.Includes(ownerType), $"{ownerType} no puede reemplazar su contenido");
        }
    }

    // Cada dueño pide su perfil: catálogo a 1600 px, banner a 2400 y comprobante a 2000, los tres en WebP con pérdida. El banner de
    // celular tiene el suyo, que limita el ancho y no el lado largo (abajo).
    [Theory]
    [InlineData(FileOwnerType.Product, 1600)]
    [InlineData(FileOwnerType.Store, 2400)]
    [InlineData(FileOwnerType.PaymentProof, 2000)]
    public async Task EachOwnerShrinksToTheLongSideOfItsProfile(FileOwnerType ownerType, int longSide)
    {
        var processed = await _processor.ProcessAsync(
            ownerType, await PngAsync(3000, 1500), TestContext.Current.CancellationToken);

        Assert.Equal((longSide, longSide / 2), (processed.Width, processed.Height));
        Assert.Equal(("image/webp", ".webp"), (processed.MimeType, processed.Extension));
        Assert.Equal("VP8 "u8.ToArray(), FirstImageChunk(processed.Content));
    }

    // Spec 2026-12-05: el banner de celular va a todo el ancho de la pantalla, así que se limita el ancho a 1200 y no el lado largo;
    // una imagen vertical no queda angosta. WebP con pérdida, sin agrandar lo chico.
    [Theory]
    [InlineData(3000, 4000, 1200, 1600)]
    [InlineData(800, 800, 800, 800)]
    public async Task TheMobileBannerIsCappedAt1200WideWithoutEnlarging(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var processed = await _processor.ProcessAsync(
            FileOwnerType.StoreMobileBanner, await PngAsync(width, height), TestContext.Current.CancellationToken);

        Assert.Equal((expectedWidth, expectedHeight), (processed.Width, processed.Height));
        Assert.Equal(("image/webp", ".webp"), (processed.MimeType, processed.Extension));
        Assert.Equal("VP8 "u8.ToArray(), FirstImageChunk(processed.Content));
    }

    // El logo se imprime en el PDF de la cotización: WebP sin pérdida (VP8L) y hasta 1024 px.
    [Fact]
    public async Task ALogoIsLosslessWebpUpTo1024()
    {
        var processed = await _processor.ProcessAsync(
            FileOwnerType.Tenant, await PngAsync(2048, 1024), TestContext.Current.CancellationToken);

        Assert.Equal((1024, 512), (processed.Width, processed.Height));
        Assert.Equal(("image/webp", ".webp"), (processed.MimeType, processed.Extension));
        Assert.Equal("VP8L"u8.ToArray(), FirstImageChunk(processed.Content));
    }

    // Spec 2026-12-05: el icono de la tienda tiene que ser cuadrado y de al menos 512 px. El rechazo lleva código propio para que el
    // backoffice lo muestre en el campo, no el genérico storage.image.invalid.
    [Theory]
    [InlineData(400, 400)]
    [InlineData(800, 600)]
    public async Task AStoreIconThatIsNotASquareOfAtLeast512IsRefused(int width, int height)
    {
        var error = await Assert.ThrowsAsync<StorageDomainException>(async () => await _processor.ProcessAsync(
            FileOwnerType.StoreIcon, await PngAsync(width, height), TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.icon_dimensions", error.Code);
    }

    // El icono procesado (la vista previa del backoffice) sale WebP sin pérdida y hasta 1024 px, como el logo.
    [Fact]
    public async Task AStoreIconIsLosslessWebpUpTo1024()
    {
        var processed = await _processor.ProcessAsync(
            FileOwnerType.StoreIcon, await PngAsync(2000, 2000), TestContext.Current.CancellationToken);

        Assert.Equal((1024, 1024), (processed.Width, processed.Height));
        Assert.Equal(("image/webp", ".webp"), (processed.MimeType, processed.Extension));
        Assert.Equal("VP8L"u8.ToArray(), FirstImageChunk(processed.Content));
    }

    // Meta no acepta WebP en el encabezado de una plantilla: un JPEG sale JPEG y un PNG con transparencia sale PNG.
    [Theory]
    [InlineData(false, "image/jpeg", ".jpg")]
    [InlineData(true, "image/png", ".png")]
    public async Task ATemplateHeaderStaysInAFormatMetaAccepts(bool transparent, string mimeType, string extension)
    {
        using var image = new Image<Rgba32>(2000, 1000, new Rgba32(30, 120, 200, transparent ? (byte)0 : (byte)255));
        await using var output = new MemoryStream();
        await image.SaveAsPngAsync(output, TestContext.Current.CancellationToken);

        var processed = await _processor.ProcessAsync(
            FileOwnerType.MessageTemplate, output.ToArray(), TestContext.Current.CancellationToken);

        Assert.Equal((mimeType, extension), (processed.MimeType, processed.Extension));
        Assert.Equal((1600, 800), (processed.Width, processed.Height));
    }

    [Fact]
    public async Task AnOwnerWithoutProfileIsRefused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _processor.ProcessAsync(
            FileOwnerType.SupportTicket, "x"u8.ToArray(), TestContext.Current.CancellationToken));
    }

    private static byte[] FirstImageChunk(byte[] webp)
    {
        var fourCc = webp[12..16];
        // VP8X es el encabezado extendido: el primer bloque de imagen viene después (ALPH, si lo hay, y luego VP8).
        if (!fourCc.AsSpan().SequenceEqual("VP8X"u8))
        {
            return fourCc;
        }

        var offset = 12;
        while (offset + 8 <= webp.Length)
        {
            var chunk = webp[offset..(offset + 4)];
            var size = BitConverter.ToInt32(webp, offset + 4);
            if (chunk.AsSpan().SequenceEqual("VP8 "u8) || chunk.AsSpan().SequenceEqual("VP8L"u8))
            {
                return chunk;
            }

            offset += 8 + size + (size & 1);
        }

        return fourCc;
    }

    private static async Task<byte[]> PngAsync(int width, int height, bool noisy = false)
    {
        using var image = new Image<Rgba32>(width, height, Color.CornflowerBlue);
        if (noisy)
        {
            // Un patrón determinista, sin Random: la prueba tiene que dar lo mismo siempre.
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    image[x, y] = new Rgba32(
                        (byte)(x * 31 ^ y * 17), (byte)(x * 7 + y * 13), (byte)(x ^ y), 255);
                }
            }
        }

        await using var output = new MemoryStream();
        await image.SaveAsPngAsync(output, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    private static async Task<byte[]> JpegWithGpsAsync()
    {
        using var image = new Image<Rgba32>(320, 240, Color.CornflowerBlue);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, new[] { new Rational(4u, 1u), new Rational(36u, 1u), new Rational(0u, 1u) });
        image.Metadata.ExifProfile = exif;

        await using var output = new MemoryStream();
        await image.SaveAsJpegAsync(output, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    private static async Task<byte[]> EncodeAsync(byte[] png, int quality)
    {
        using var image = Image.Load(png);
        await using var output = new MemoryStream();
        await image.SaveAsWebpAsync(
            output,
            new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, Quality = quality },
            TestContext.Current.CancellationToken);
        return output.ToArray();
    }
}
