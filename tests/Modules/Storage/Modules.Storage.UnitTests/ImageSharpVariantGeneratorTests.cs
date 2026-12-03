using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Modules.Storage.UnitTests;

public sealed class ImageSharpVariantGeneratorTests
{
    [Fact]
    public async Task GeneratesWebpThumbnailWithinBoundingBox()
    {
        using var source = new Image<Rgba32>(640, 320, Color.CornflowerBlue);
        await using var input = new MemoryStream();
        await source.SaveAsPngAsync(input, TestContext.Current.CancellationToken);
        var generator = new ImageSharpVariantGenerator();

        var variants = await generator.GenerateAsync(
            input.ToArray(), TestContext.Current.CancellationToken);

        var thumbnail = Assert.Single(variants);
        Assert.Equal("thumbnail", thumbnail.Name);
        Assert.Equal("image/webp", thumbnail.MimeType);
        Assert.Equal("webp", thumbnail.Extension);
        Assert.Equal(320, thumbnail.Width);
        Assert.Equal(160, thumbnail.Height);
        Assert.NotEmpty(thumbnail.Content);
    }

    // TIFF concentra los vectores de los avisos de ImageSharp 3.1.12 que el contenido subido puede
    // alcanzar: un TIFF válido tiene que fallar como imagen inválida aunque se decodifique bien.
    [Fact]
    public async Task AValidTiffIsRejectedAsInvalid()
    {
        using var source = new Image<Rgba32>(16, 16, Color.CornflowerBlue);
        await using var input = new MemoryStream();
        await source.SaveAsTiffAsync(input, TestContext.Current.CancellationToken);
        var generator = new ImageSharpVariantGenerator();

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            generator.GenerateAsync(input.ToArray(), TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    // Semilla 232: firma FF D8 FF con bytes dañados que ImageSharp 3.1.12 decodifica con NullReferenceException
    // (mismo hallazgo que ImageSharpMessagingImageCompressor). Tiene que ser imagen inválida, no un 500.
    [Theory]
    [InlineData(232)]
    public async Task ACorruptJpegWithSeededBytesIsRejectedAsInvalid(int seed)
    {
        var bytes = new byte[2048];
        new Random(seed).NextBytes(bytes);
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        var generator = new ImageSharpVariantGenerator();

        var error = await Assert.ThrowsAsync<StorageDomainException>(() =>
            generator.GenerateAsync(bytes, TestContext.Current.CancellationToken));

        Assert.Equal("storage.image.invalid", error.Code);
    }

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("image/webp", true)]
    [InlineData("application/pdf", false)]
    public void SupportsOnlyImages(string mimeType, bool expected)
    {
        var generator = new ImageSharpVariantGenerator();

        Assert.Equal(expected, generator.Supports(mimeType));
    }
}
