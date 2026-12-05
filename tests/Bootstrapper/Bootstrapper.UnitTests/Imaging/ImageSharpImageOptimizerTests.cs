using System.Buffers.Binary;
using System.Text;
using BuildingBlocks.Application.Imaging;
using BuildingBlocks.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace Bootstrapper.UnitTests.Imaging;

/// <summary>
/// El motor de optimización compartido (spec 2026-12-03, R0 y R2). Vive en BuildingBlocks.Infrastructure, que no tiene proyecto de
/// pruebas propio; se prueba acá porque Bootstrapper lo registra y es su único consumidor directo.
/// </summary>
public sealed class ImageSharpImageOptimizerTests
{
    private readonly ImageSharpImageOptimizer _optimizer = new();

    [Theory]
    [InlineData("jpeg", 4000, 3000, 1600, 1200)]
    [InlineData("png", 3000, 1500, 1600, 800)]
    [InlineData("png", 1500, 3000, 800, 1600)]
    public async Task ALargeImageIsReducedToTheProfileLongSide(
        string format, int width, int height, int expectedWidth, int expectedHeight)
    {
        var source = format == "jpeg" ? Jpeg(Solid(width, height)) : Png(Solid(width, height));

        var image = await OptimizeAsync(source, ImageProfiles.CatalogPhoto);

        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        var info = Image.Identify(image.Content);
        Assert.Equal((expectedWidth, expectedHeight), (info.Width, info.Height));
    }

    [Fact]
    public async Task ASmallImageIsNotEnlarged()
    {
        var image = await OptimizeAsync(Png(Noisy(800, 600)), ImageProfiles.CatalogPhoto);

        Assert.Equal((800, 600), (image.Width, image.Height));
    }

    [Fact]
    public async Task TheCatalogPhotoIsLossyWebp()
    {
        var image = await OptimizeAsync(Png(Noisy(640, 480)), ImageProfiles.CatalogPhoto);

        Assert.Equal("image/webp", image.MimeType);
        Assert.Equal(".webp", image.Extension);
        Assert.Equal(WebpKind.Lossy, KindOf(image.Content));
    }

    // R2: la miniatura de un PNG salía sin pérdida porque el codificador no fijaba FileFormat.
    [Fact]
    public async Task TheThumbnailOfAPngIsLossyWebpAt320()
    {
        var image = await OptimizeAsync(Png(Noisy(640, 320)), ImageProfiles.Thumbnail);

        Assert.Equal(WebpKind.Lossy, KindOf(image.Content));
        Assert.Equal((320, 160), (image.Width, image.Height));
    }

    [Fact]
    public async Task TheLogoIsLosslessWebp()
    {
        var image = await OptimizeAsync(Png(Noisy(300, 200)), ImageProfiles.Logo);

        Assert.Equal("image/webp", image.MimeType);
        Assert.Equal(WebpKind.Lossless, KindOf(image.Content));
    }

    [Fact]
    public async Task ThePaymentProofKeepsItsLongSideOf2000()
    {
        var image = await OptimizeAsync(Png(Solid(3000, 1500)), ImageProfiles.PaymentProof);

        Assert.Equal((2000, 1000), (image.Width, image.Height));
        Assert.Equal(WebpKind.Lossy, KindOf(image.Content));
    }

    [Fact]
    public async Task WhatsAppGetsAJpegWithTransparencyFlattenedOnWhite()
    {
        var image = await OptimizeAsync(Png(new Image<Rgba32>(64, 64, new Rgba32(0, 0, 0, 0))), ImageProfiles.WhatsApp);

        Assert.Equal("image/jpeg", image.MimeType);
        Assert.Equal(".jpg", image.Extension);
        using var decoded = Image.Load<Rgb24>(image.Content);
        var pixel = decoded[32, 32];
        Assert.True(pixel.R > 245 && pixel.G > 245 && pixel.B > 245, $"esperaba blanco y salió {pixel}");
    }

    // Decisión del owner (2026-12-03): lo que va a WhatsApp sale a calidad 80. El resultado es exactamente el JPEG q80 de los mismos
    // píxeles; la imagen es ruidosa para que q80 y q85 difieran.
    [Fact]
    public async Task WhatsAppIsJpegAtQuality80()
    {
        var png = Png(Noisy(640, 480));

        var image = await OptimizeAsync(png, ImageProfiles.WhatsApp);

        using var reference = Image.Load<Rgba32>(png);
        using var stream = new MemoryStream();
        reference.Save(stream, new JpegEncoder { Quality = 80, SkipMetadata = true });
        Assert.Equal(stream.ToArray(), image.Content);
    }

    // En Mensajería un WebP sale como sticker, nunca como foto: el perfil de WhatsApp no lo decodifica.
    [Fact]
    public async Task WhatsAppDoesNotAcceptAWebp()
    {
        var webp = Encode(Solid(64, 64), new WebpEncoder());

        var result = await _optimizer.OptimizeAsync(webp, ImageProfiles.WhatsApp, TestContext.Current.CancellationToken);

        Assert.Equal(ImageOptimizationStatus.NotAnImage, result.Status);
    }

    [Fact]
    public async Task ATransparentPngStaysTransparentInWebp()
    {
        using var source = new Image<Rgba32>(200, 100, new Rgba32(0, 0, 0, 0));
        for (var x = 100; x < 200; x++)
        {
            for (var y = 0; y < 100; y++)
            {
                source[x, y] = new Rgba32(200, 30, 30, 255);
            }
        }

        var image = await OptimizeAsync(Png(source), ImageProfiles.CatalogPhoto);

        Assert.Equal("image/webp", image.MimeType);
        using var decoded = Image.Load<Rgba32>(image.Content);
        Assert.True(decoded[20, 50].A < 10, $"esperaba transparente y salió {decoded[20, 50]}");
        Assert.True(decoded[180, 50].A > 245, $"esperaba opaco y salió {decoded[180, 50]}");
    }

    [Fact]
    public async Task TheTemplateHeaderIsJpegWhenOpaqueAndPngWhenTransparent()
    {
        var opaque = await OptimizeAsync(Png(Noisy(300, 200)), ImageProfiles.MessageTemplateHeader);
        using var halfTransparent = Noisy(300, 200);
        halfTransparent[10, 10] = new Rgba32(0, 0, 0, 0);
        var transparent = await OptimizeAsync(Png(halfTransparent), ImageProfiles.MessageTemplateHeader);

        Assert.Equal("image/jpeg", opaque.MimeType);
        Assert.Equal("image/png", transparent.MimeType);
        Assert.Equal(".png", transparent.Extension);
        using var decoded = Image.Load<Rgba32>(transparent.Content);
        Assert.Equal(0, decoded[10, 10].A);
    }

    // Spec 2026-12-05 (icono de la tienda): las variantes del icono salen PNG, sin calidad que declarar, y conservan la
    // transparencia (la de 180 de iOS también: aplanarla sería otra decisión de producto, § 8).
    [Fact]
    public async Task APngProfileGivesAPngThatKeepsTransparency()
    {
        using var source = new Image<Rgba32>(400, 400, new Rgba32(0, 0, 0, 0));
        for (var x = 200; x < 400; x++)
        {
            for (var y = 0; y < 400; y++)
            {
                source[x, y] = new Rgba32(200, 30, 30, 255);
            }
        }

        var image = await OptimizeAsync(Png(source), ImageProfiles.StoreIcon192);

        Assert.Null(ImageProfiles.StoreIcon192.Quality);
        Assert.Equal(("image/png", ".png"), (image.MimeType, image.Extension));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, image.Content[..4]);
        Assert.Equal((192, 192), (image.Width, image.Height));
        using var decoded = Image.Load<Rgba32>(image.Content);
        Assert.True(decoded[20, 96].A < 10, $"esperaba transparente y salió {decoded[20, 96]}");
        Assert.True(decoded[180, 96].A > 245, $"esperaba opaco y salió {decoded[180, 96]}");
    }

    // Spec 2026-12-05, § 4.1: el perfil con SquareMinSide mide la fuente antes de decodificar. Una de 2049×2048 saldría 1024×1024
    // al reducir, y por eso se mide lo que entra y no lo que sale. El tope de 40 MP se mide primero (6400² = 40,96 MP).
    [Theory]
    [InlineData(400, 400, ImageOptimizationStatus.DimensionsNotAllowed)]
    [InlineData(800, 600, ImageOptimizationStatus.DimensionsNotAllowed)]
    [InlineData(2049, 2048, ImageOptimizationStatus.DimensionsNotAllowed)]
    [InlineData(512, 512, ImageOptimizationStatus.Optimized)]
    [InlineData(2000, 2000, ImageOptimizationStatus.Optimized)]
    [InlineData(6400, 6400, ImageOptimizationStatus.TooLarge)]
    public async Task TheStoreIconMustBeASquareOfAtLeast512(int width, int height, ImageOptimizationStatus expected)
    {
        var png = Encode(new Image<L8>(width, height, new L8(128)), new PngEncoder());

        var result = await _optimizer.OptimizeAsync(png, ImageProfiles.StoreIcon, TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected is ImageOptimizationStatus.Optimized, result.Succeeded);
    }

    // Una foto de celular trae la ubicación en el EXIF y termina en una URL pública.
    [Theory]
    [InlineData(4000)]
    [InlineData(300)]
    public async Task ExifIsDropped(int width)
    {
        using var source = Noisy(width, 300);
        source.Metadata.ExifProfile = GpsExif();
        var jpeg = Jpeg(source);
        Assert.NotNull(Image.Identify(jpeg).Metadata.ExifProfile);

        var image = await OptimizeAsync(jpeg, ImageProfiles.CatalogPhoto);

        var metadata = Image.Identify(image.Content).Metadata;
        Assert.Null(metadata.ExifProfile);
        Assert.Null(metadata.IccProfile);
        Assert.Null(metadata.XmpProfile);
    }

    [Fact]
    public async Task TheExifOrientationIsAppliedToThePixels()
    {
        using var source = Solid(300, 200);
        source.Metadata.ExifProfile = new ExifProfile();
        source.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);

        var image = await OptimizeAsync(Jpeg(source), ImageProfiles.CatalogPhoto);

        Assert.Equal((200, 300), (image.Width, image.Height));
    }

    // Spec 2026-12-05 (banner de celular): con MaxWidth la salida cabe en una caja de ancho MaxWidth y alto MaxLongSide, sin agrandar.
    private static readonly ImageProfile WidthCapped = new(
        "width-capped", 16383, ImageOutputFormat.WebpLossy, 80, MaxWidth: 1200);

    [Theory]
    [InlineData(3000, 4000, 1200, 1600)]
    [InlineData(4000, 3000, 1200, 900)]
    [InlineData(800, 800, 800, 800)]
    public async Task AMaxWidthCapsTheWidthAndKeepsTheProportionWithoutEnlarging(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var image = await OptimizeAsync(Png(Solid(width, height)), WidthCapped);

        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        var info = Image.Identify(image.Content);
        Assert.Equal((expectedWidth, expectedHeight), (info.Width, info.Height));
    }

    // Una foto de celular guardada a 4000×3000 con orientación 6 se ve 3000×4000: el ancho se mide ya orientado.
    [Fact]
    public async Task AMaxWidthIsMeasuredAfterTheExifOrientation()
    {
        using var source = Solid(4000, 3000);
        source.Metadata.ExifProfile = new ExifProfile();
        source.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);

        var image = await OptimizeAsync(Jpeg(source), WidthCapped);

        Assert.Equal((1200, 1600), (image.Width, image.Height));
    }

    // Una foto de 1500×1000 con orientación 6 se ve 1000×1500: cabe en el ancho de 1200, así que sale sin reducir y girada.
    [Fact]
    public async Task AnOrientedImageThatFitsTheMaxWidthIsOnlyTurned()
    {
        using var source = Solid(1500, 1000);
        source.Metadata.ExifProfile = new ExifProfile();
        source.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);

        var image = await OptimizeAsync(Jpeg(source), WidthCapped);

        Assert.Equal((1000, 1500), (image.Width, image.Height));
    }

    // El decodificador de JPEG sólo reduce al leer si el resultado sigue cubriendo los DOS lados del TargetSize: pedir la caja
    // (1200×16383) nunca reduce, así que se pide el tamaño final ya ajustado, en los ejes de la fuente.
    [Theory]
    [InlineData(3000, 4000, false, 1200, 16383, 1200, 1600)]
    [InlineData(7744, 5164, false, 1200, 16383, 1200, 800)]
    [InlineData(4000, 3000, true, 1200, 16383, 1600, 1200)]
    [InlineData(7744, 5164, false, 2400, 2400, 2400, 1600)]
    public void TheDecodeTargetIsTheFinalSizeInTheAxesOfTheSource(
        int width, int height, bool turnsQuarter, int boxWidth, int boxHeight, int expectedWidth, int expectedHeight)
    {
        var target = ImageSharpImageOptimizer.DecodeTargetSize(width, height, turnsQuarter, new Size(boxWidth, boxHeight));

        Assert.Equal((expectedWidth, expectedHeight), (target.Width, target.Height));
    }

    [Fact]
    public void TheDecodeTargetLetsTheJpegDecoderShrinkWhileTheBoxDoesNot()
    {
        var content = Jpeg(Solid(4000, 3000));
        var box = new Size(1200, 16383);
        var target = ImageSharpImageOptimizer.DecodeTargetSize(4000, 3000, turnsQuarter: false, box);

        var withBox = DecodedWidth(content, box);
        var withTarget = DecodedWidth(content, target);

        Assert.Equal(4000, withBox);
        Assert.True(withTarget < 4000, $"The decoder should shrink with TargetSize {target}, but it decoded {withTarget} px wide.");
    }

    // IdctOnly mide lo que reduce el decodificador al leer (la escala de la transformada), sin el Resize final que haría el modo
    // combinado: es lo que decide cuánta memoria se materializa.
    private static int DecodedWidth(byte[] content, Size targetSize)
    {
        var options = new JpegDecoderOptions
        {
            GeneralOptions = new DecoderOptions { TargetSize = targetSize },
            ResizeMode = JpegDecoderResizeMode.IdctOnly,
        };
        using var image = JpegDecoder.Instance.Decode<Rgba32>(options, new MemoryStream(content));
        return image.Width;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task AMaxWidthThatIsNotPositiveIsAMisdeclaredProfile(int maxWidth)
    {
        var profile = WidthCapped with { MaxWidth = maxWidth };

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _optimizer.OptimizeAsync(Png(Solid(64, 64)), profile, TestContext.Current.CancellationToken));
    }

    // GHSA-44ch-5xxf-8g8f: el decodificador de PNG de 3.1.12 se cuelga o agota la memoria con perfiles heredados en los bloques de
    // texto. Con SkipMetadata no los lee: el perfil EXIF heredado de esta imagen (orientación 6) no gira el resultado.
    [Fact]
    public async Task APngLegacyTextProfileIsNotReadAsMetadata()
    {
        var png = PngWithLegacyExifOrientation6(Png(Solid(300, 200)));
        // Sin esto la prueba pasaría en falso si ImageSharp no leyera el perfil heredado.
        var legacy = Image.Identify(png).Metadata.ExifProfile;
        Assert.NotNull(legacy);
        Assert.True(legacy.TryGetValue(ExifTag.Orientation, out var orientation));
        Assert.Equal((ushort)6, orientation.Value);

        var image = await OptimizeAsync(png, ImageProfiles.CatalogPhoto);

        Assert.Equal((300, 200), (image.Width, image.Height));
    }

    // Nunca empeora: un JPEG chico que ya está muy comprimido no se recodifica a q80 para quedar más pesado. Sale su mismo contenido,
    // sólo sin metadatos.
    [Fact]
    public async Task AnAlreadyOptimizedJpegIsKeptWithoutMetadata()
    {
        using var source = Noisy(300, 200);
        source.Metadata.ExifProfile = GpsExif();
        var jpeg = Encode(source, new JpegEncoder { Quality = 40 });

        var image = await OptimizeAsync(jpeg, ImageProfiles.WhatsApp);

        Assert.True(image.Content.Length <= jpeg.Length, $"{image.Content.Length} > {jpeg.Length}");
        Assert.Null(Image.Identify(image.Content).Metadata.ExifProfile);
        Assert.Equal(PixelsOf(jpeg), PixelsOf(image.Content));
        Assert.Equal("image/jpeg", image.MimeType);
    }

    // Revisión final: «nunca empeora» sólo conserva un JPEG baseline o progresivo con Huffman (SOF0, SOF1, SOF2). Uno aritmético
    // (SOF9–SOF11), sin pérdida o jerárquico se recodifica: no todos los visores ni Meta lo leen. ImageSharp no codifica aritmético,
    // así que se cambia el byte del SOF de un JPEG suyo: el recorrido sólo mira el marcador.
    [Theory]
    [InlineData(0xC0, true)]
    [InlineData(0xC1, true)]
    [InlineData(0xC2, true)]
    [InlineData(0xC3, false)]
    [InlineData(0xC9, false)]
    [InlineData(0xCA, false)]
    [InlineData(0xCB, false)]
    public void OnlyAHuffmanBaselineOrProgressiveJpegIsKeepable(byte sof, bool keepable)
    {
        var jpeg = Encode(Noisy(60, 40), new JpegEncoder { Quality = 40 });
        var at = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xC0]);
        Assert.True(at > 0, "el JPEG de ImageSharp no trae SOF0");
        jpeg[at + 1] = sof;

        Assert.Equal(keepable, ImageSharpImageOptimizer.HasKeepableJpegCoding(jpeg));
    }

    [Fact]
    public async Task AnAlreadyOptimizedWebpIsKept()
    {
        var webp = Encode(Noisy(300, 200), new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, Quality = 30 });

        var image = await OptimizeAsync(webp, ImageProfiles.CatalogPhoto);

        Assert.Equal(webp, image.Content);
    }

    // El tope de píxeles mira ancho por alto de un frame: un WebP o PNG animado decodificaría todos sus frames. Sólo se decodifica y
    // se codifica el primero, y una animación nunca se publica tal cual por el camino «nunca empeora». El PNG animado no se arma acá:
    // ImageSharp 3.1.12 no lee de vuelta el APNG que escribe (InvalidImageContentException en Identify); su lado de «nunca empeora» lo
    // cubre ImageMetadataStripperTests.
    [Theory]
    [InlineData("webp", 1700)]
    [InlineData("webp", 300)]
    public async Task OnlyTheFirstFrameOfAnAnimationIsDecoded(string format, int width)
    {
        using var animation = Noisy(width, 100);
        for (var frame = 1; frame < 4; frame++)
        {
            using var next = new Image<Rgba32>(width, 100, new Rgba32((byte)(frame * 60), 20, 200, 255));
            animation.Frames.AddFrame(next.Frames.RootFrame);
        }

        using var stream = new MemoryStream();
        animation.Save(stream, format == "webp" ? new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, Quality = 10 } : new PngEncoder());
        var source = stream.ToArray();
        // Sin esto la prueba pasaría en falso si el codificador no hubiera escrito la animación.
        Assert.Equal(4, Image.Identify(source).FrameMetadataCollection.Count);

        var image = await OptimizeAsync(source, ImageProfiles.CatalogPhoto);

        using var decoded = Image.Load(image.Content);
        Assert.Equal(1, decoded.Frames.Count);
    }

    [Fact]
    public async Task ABeyondFortyMegapixelImageIsTooLarge()
    {
        var png = Encode(new Image<L8>(6500, 6300, new L8(128)), new PngEncoder());

        var result = await _optimizer.OptimizeAsync(png, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);

        Assert.Equal(ImageOptimizationStatus.TooLarge, result.Status);
    }

    // TIFF concentra los vectores de los avisos de ImageSharp 3.1.12 que el contenido subido puede alcanzar.
    [Fact]
    public async Task AValidTiffIsNotAnImage()
    {
        var tiff = Encode(Solid(16, 16), new SixLabors.ImageSharp.Formats.Tiff.TiffEncoder());

        var result = await _optimizer.OptimizeAsync(tiff, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);

        Assert.Equal(ImageOptimizationStatus.NotAnImage, result.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorruptBytesAreNotAnImage(bool withPngSignature)
    {
        byte[] corrupt = withPngSignature
            ? [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. "not really a png"u8.ToArray()]
            : "not an image at all"u8.ToArray();

        var result = await _optimizer.OptimizeAsync(corrupt, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);

        Assert.Equal(ImageOptimizationStatus.NotAnImage, result.Status);
    }

    // Semilla fija, no Random.Shared: la 232 hace que ImageSharp 3.1.12 lance NullReferenceException en JpegDecoderCore.ParseStream
    // (commits 78e1bcf03 y 112cc40bd). Es contenido roto, no un 500.
    [Theory]
    [InlineData(232)]
    public async Task ACorruptJpegWithSeededBytesIsNotAnImage(int seed)
    {
        var bytes = new byte[2048];
        new Random(seed).NextBytes(bytes);
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;

        foreach (var profile in new[] { ImageProfiles.CatalogPhoto, ImageProfiles.WhatsApp, ImageProfiles.Thumbnail })
        {
            var result = await _optimizer.OptimizeAsync(bytes, profile, TestContext.Current.CancellationToken);

            Assert.Equal(ImageOptimizationStatus.NotAnImage, result.Status);
        }
    }

    [Fact]
    public async Task CancellationIsNotSwallowed()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _optimizer.OptimizeAsync(Png(Solid(64, 64)), ImageProfiles.CatalogPhoto, cancelled.Token));
    }

    // Falla 4: cada optimización decodifica la imagen entera. Con el cupo ocupado la siguiente espera, y el cupo se devuelve al
    // terminar, también cuando el archivo no es una imagen.
    [Fact]
    public async Task OptimizationsWaitForTheConcurrencyCap()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var optimizer = new ImageSharpImageOptimizer(gate);
        var png = Png(Solid(64, 64));
        await gate.WaitAsync(TestContext.Current.CancellationToken);

        var pending = optimizer.OptimizeAsync(png, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted, "la optimización no esperó el cupo");

        gate.Release();
        Assert.True((await pending).Succeeded);
        Assert.Equal(1, gate.CurrentCount);

        await optimizer.OptimizeAsync("nope"u8.ToArray(), ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);
        Assert.Equal(1, gate.CurrentCount);
    }

    // Revisión final: un decode lento no se queda con el cupo. Al vencer el tope de tiempo la imagen cuenta como inválida (el archivo
    // va a cuarentena, no un 500) y el cupo vuelve. 12 MP tardan mucho más que 1 ms en decodificarse y recodificarse.
    [Fact]
    public async Task ASlowOptimizationTimesOutAsAnInvalidImageAndGivesTheSlotBack()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var optimizer = new ImageSharpImageOptimizer(gate, TimeSpan.FromMilliseconds(1));
        using var large = Solid(4000, 3000);
        var png = Png(large);

        var result = await optimizer.OptimizeAsync(png, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);

        Assert.Equal(ImageOptimizationStatus.NotAnImage, result.Status);
        Assert.Equal(1, gate.CurrentCount);
    }

    [Fact]
    public void ATimeoutThatIsNotPositiveIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageSharpImageOptimizer(TimeSpan.Zero));
    }

    private async Task<OptimizedImage> OptimizeAsync(byte[] content, ImageProfile profile)
    {
        var result = await _optimizer.OptimizeAsync(content, profile, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, $"esperaba una imagen y salió {result.Status}");
        return result.Image;
    }

    private enum WebpKind { Lossy, Lossless, Unknown }

    // VP8 (con pérdida) o VP8L (sin pérdida), directo o detrás de VP8X (y ALPH, si hay alfa).
    private static WebpKind KindOf(byte[] webp)
    {
        Assert.Equal("RIFF"u8.ToArray(), webp[..4]);
        Assert.Equal("WEBP"u8.ToArray(), webp[8..12]);
        var offset = 12;
        while (offset + 8 <= webp.Length)
        {
            var fourCc = Encoding.ASCII.GetString(webp, offset, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(webp.AsSpan(offset + 4));
            switch (fourCc)
            {
                case "VP8 ": return WebpKind.Lossy;
                case "VP8L": return WebpKind.Lossless;
            }

            offset += 8 + size + (size & 1);
        }

        return WebpKind.Unknown;
    }

    private static Image<Rgba32> Solid(int width, int height) => new(width, height, new Rgba32(10, 120, 200, 255));

    // Un patrón determinista, sin Random: la prueba tiene que dar lo mismo siempre.
    private static Image<Rgba32> Noisy(int width, int height)
    {
        var image = new Image<Rgba32>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image[x, y] = new Rgba32((byte)(x * 31 ^ y * 17), (byte)(x * 7 + y * 13), (byte)(x ^ y), 255);
            }
        }

        return image;
    }

    private static ExifProfile GpsExif()
    {
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, new[] { new Rational(4u, 1u), new Rational(36u, 1u), new Rational(0u, 1u) });
        exif.SetValue(ExifTag.Make, "PrivateCamera");
        return exif;
    }

    private static byte[] Png(Image<Rgba32> image) => Encode(image, new PngEncoder());

    private static byte[] Jpeg(Image<Rgba32> image) => Encode(image, new JpegEncoder());

    private static byte[] Encode<TPixel>(Image<TPixel> image, SixLabors.ImageSharp.Formats.ImageEncoder encoder)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (image)
        {
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            return stream.ToArray();
        }
    }

    private static Rgba32[] PixelsOf(byte[] content)
    {
        using var image = Image.Load<Rgba32>(content);
        var pixels = new Rgba32[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    // Inserta un bloque tEXt «Raw profile type exif» (el formato heredado de ImageMagick) justo después del IHDR.
    private static byte[] PngWithLegacyExifOrientation6(byte[] png)
    {
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Orientation, (ushort)6);
        byte[] blob = [.. "Exif\0\0"u8.ToArray(), .. exif.ToByteArray()!];
        var hex = new StringBuilder();
        for (var i = 0; i < blob.Length; i++)
        {
            if (i % 36 == 0)
            {
                hex.Append('\n');
            }

            hex.Append(blob[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        var text = $"\nexif\n{blob.Length,8}{hex}\n";
        byte[] data = [.. Encoding.Latin1.GetBytes("Raw profile type exif"), 0, .. Encoding.Latin1.GetBytes(text)];
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        "tEXt"u8.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32(chunk.AsSpan(4, 4 + data.Length)));

        const int AfterIhdr = 8 + 25;
        return [.. png[..AfterIhdr], .. chunk, .. png[AfterIhdr..]];
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
