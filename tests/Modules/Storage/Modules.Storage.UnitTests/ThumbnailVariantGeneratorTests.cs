using System.Buffers.Binary;
using BuildingBlocks.Infrastructure.Imaging;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace Modules.Storage.UnitTests;

public sealed class ThumbnailVariantGeneratorTests
{
    private readonly ThumbnailVariantGenerator _generator = new(new ImageSharpImageOptimizer());

    [Fact]
    public async Task GeneratesWebpThumbnailWithinBoundingBox()
    {
        using var source = new Image<Rgba32>(640, 320, Color.CornflowerBlue);
        await using var input = new MemoryStream();
        await source.SaveAsPngAsync(input, TestContext.Current.CancellationToken);

        var variants = await _generator.GenerateAsync(
            FileOwnerType.Product, input.ToArray(), TestContext.Current.CancellationToken);

        var thumbnail = Assert.Single(variants);
        Assert.Equal("thumbnail", thumbnail.Name);
        Assert.Equal("image/webp", thumbnail.MimeType);
        Assert.Equal("webp", thumbnail.Extension);
        Assert.Equal(320, thumbnail.Width);
        Assert.Equal(160, thumbnail.Height);
        Assert.NotEmpty(thumbnail.Content);
    }

    // Spec 2026-12-03, R2: la miniatura de un PNG salía WebP sin pérdida (VP8L) porque el codificador no fijaba FileFormat, y pesaba
    // casi lo mismo que el original. Ahora sale con pérdida (VP8), con o sin VP8X delante.
    [Fact]
    public async Task TheThumbnailOfAPngIsLossyWebp()
    {
        using var source = new Image<Rgba32>(640, 480);
        for (var y = 0; y < 480; y++)
        {
            for (var x = 0; x < 640; x++)
            {
                source[x, y] = new Rgba32((byte)(x * 31 ^ y * 17), (byte)(x * 7 + y * 13), (byte)(x ^ y), 255);
            }
        }

        await using var input = new MemoryStream();
        await source.SaveAsPngAsync(input, TestContext.Current.CancellationToken);

        var thumbnail = Assert.Single(await _generator.GenerateAsync(FileOwnerType.Product, input.ToArray(), TestContext.Current.CancellationToken));

        Assert.Equal("VP8 ", FirstImageChunkOf(thumbnail.Content));
    }

    // TIFF concentra los vectores de los avisos de ImageSharp 3.1.12 que el contenido subido puede
    // alcanzar: un TIFF válido tiene que fallar como imagen inválida aunque se decodifique bien.
    [Fact]
    public async Task AValidTiffIsRejectedAsInvalid()
    {
        using var source = new Image<Rgba32>(16, 16, Color.CornflowerBlue);
        await using var input = new MemoryStream();
        await source.SaveAsTiffAsync(input, TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            _generator.GenerateAsync(FileOwnerType.Product, input.ToArray(), TestContext.Current.CancellationToken));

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
            _generator.GenerateAsync(FileOwnerType.Product, bytes, TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    [Fact]
    public async Task ABeyondFortyMegapixelImageExceedsTheProcessingLimit()
    {
        using var source = new Image<L8>(6500, 6300, new L8(128));
        await using var input = new MemoryStream();
        await source.SaveAsync(input, new PngEncoder(), TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            _generator.GenerateAsync(FileOwnerType.Product, input.ToArray(), TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.dimensions_too_large", error.Code);
    }

    // Spec 2026-12-05: el icono de la tienda suma las tres variantes PNG que piden el manifest (192 y 512) y el apple-touch-icon de iOS
    // (180), de lado exacto. La entrada ya viene cuadrada (el procesado lo exige), así que ResizeMode.Max da el cuadrado justo.
    [Fact]
    public async Task AStoreIconAlsoGetsItsThreePngVariants()
    {
        var variants = await _generator.GenerateAsync(
            FileOwnerType.StoreIcon, await SquarePngAsync(1024), TestContext.Current.CancellationToken);

        Assert.Equal(["thumbnail", "icon-192", "icon-512", "icon-180"], variants.Select(variant => variant.Name));
        Assert.Equal("image/webp", variants[0].MimeType);
        foreach (var (name, side) in new[] { ("icon-192", 192), ("icon-512", 512), ("icon-180", 180) })
        {
            var variant = Assert.Single(variants, candidate => candidate.Name == name);
            Assert.Equal(("image/png", "png"), (variant.MimeType, variant.Extension));
            Assert.Equal((side, side), (variant.Width, variant.Height));
            var info = Image.Identify(variant.Content);
            Assert.Equal((side, side), (info.Width, info.Height));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, variant.Content[..4]);
        }
    }

    // Nunca agranda: con un icono de 512 la variante de 512 queda de 512.
    [Fact]
    public async Task AStoreIconOf512KeepsItsSideInThe512Variant()
    {
        var variants = await _generator.GenerateAsync(
            FileOwnerType.StoreIcon, await SquarePngAsync(512), TestContext.Current.CancellationToken);

        var icon512 = Assert.Single(variants, candidate => candidate.Name == "icon-512");
        Assert.Equal((512, 512), (icon512.Width, icon512.Height));
    }

    // El banner (de escritorio y de celular) y la foto de producto siguen con sólo la miniatura.
    [Theory]
    [InlineData(FileOwnerType.Store)]
    [InlineData(FileOwnerType.StoreMobileBanner)]
    [InlineData(FileOwnerType.Product)]
    public async Task OtherOwnersOnlyGetTheThumbnail(FileOwnerType ownerType)
    {
        var variants = await _generator.GenerateAsync(
            ownerType, await SquarePngAsync(1024), TestContext.Current.CancellationToken);

        Assert.Equal(["thumbnail"], variants.Select(variant => variant.Name));
    }

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("image/webp", true)]
    [InlineData("application/pdf", false)]
    public void SupportsOnlyImages(string mimeType, bool expected)
    {
        Assert.Equal(expected, _generator.Supports(mimeType));
    }

    private static async Task<byte[]> SquarePngAsync(int side)
    {
        using var source = new Image<Rgba32>(side, side, Color.CornflowerBlue);
        await using var output = new MemoryStream();
        await source.SaveAsPngAsync(output, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    private static string FirstImageChunkOf(byte[] webp)
    {
        var offset = 12;
        while (offset + 8 <= webp.Length)
        {
            var fourCc = System.Text.Encoding.ASCII.GetString(webp, offset, 4);
            if (fourCc is "VP8 " or "VP8L")
            {
                return fourCc;
            }

            var size = BinaryPrimitives.ReadInt32LittleEndian(webp.AsSpan(offset + 4));
            offset += 8 + size + (size & 1);
        }

        return "none";
    }
}
