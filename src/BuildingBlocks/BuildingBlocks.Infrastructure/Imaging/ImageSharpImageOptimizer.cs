using System.Buffers.Binary;
using System.Diagnostics;
using BuildingBlocks.Application.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace BuildingBlocks.Infrastructure.Imaging;

/// <summary>
/// El único adaptador de ImageSharp del backend (spec 2026-12-03, R0). Una sola <see cref="Configuration"/> restringida, un solo
/// tope de píxeles y un solo filtro de excepciones: un aviso nuevo de ImageSharp se cierra acá y en ningún otro lado.
/// <list type="bullet">
/// <item>Sólo registra JPEG, PNG y WebP. TIFF queda fuera a propósito: concentra cinco de los seis avisos suprimidos de 3.1.12 (ver
/// <c>NuGetAuditSuppress</c> en Directory.Build.props), y ImageSharp detecta el formato por el contenido y no por el MIME, así que
/// con la configuración por defecto un TIFF subido con MIME de imagen llegaría al decodificador.</item>
/// <item>Nunca usa <c>ColorProfileHandling.Convert</c> (GHSA-gwg2-r3hj-4w44): el perfil ICC se descarta sin convertir.</item>
/// <item>Lee los PNG con <c>SkipMetadata</c> (GHSA-44ch-5xxf-8g8f, sin arreglo en 3.1.x): los perfiles heredados de los bloques de
/// texto agotan la memoria o cuelgan el decodificador. Se pierde la orientación EXIF del PNG, que casi nunca la usa.</item>
/// <item>Mide antes de decodificar (40 MP) y, si hay que reducir, pide <c>TargetSize</c>: el decodificador de JPEG baja la escala al
/// leer y una foto de 40 MP no se materializa a tamaño completo.</item>
/// <item>Un tope de optimizaciones simultáneas por proceso: cada una decodifica la imagen entera en memoria.</item>
/// </list>
/// </summary>
public sealed class ImageSharpImageOptimizer : IImageOptimizer
{
    internal const long MaximumSourcePixels = 40_000_000;

    // Cada optimización puede ocupar decenas de MB al decodificar; dos a la vez por pod acotan el pico sin hacer esperar de más a
    // una subida normal, que tarda menos de un segundo.
    internal const int DefaultMaxConcurrency = 2;

    private static readonly Configuration Restricted = new(
        new JpegConfigurationModule(),
        new PngConfigurationModule(),
        new WebpConfigurationModule());

    // Sólo se decodifica y se codifica el primer frame (MaxFrames = 1 en todas las DecoderOptions): el tope de píxeles mide un frame,
    // y un WebP o PNG animado con muchos frames lo multiplicaría al decodificarlos todos.
    private const int MaxFrames = 1;

    private static readonly DecoderOptions DetectOptions = new() { Configuration = Restricted, MaxFrames = MaxFrames };

    // Tope de tiempo de una optimización, contado desde que tiene cupo. Una foto de 40 MP (el tope) se decodifica reducida y se
    // recodifica en uno a tres segundos en un pod; 30 s dejan diez veces de margen para un pod cargado y aun así devuelven el cupo
    // antes de que la subida se dé por perdida. Configurable con Imaging:OptimizationTimeout (PlatformCoreRegistration.AddPlatformCore).
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _gate;
    private readonly TimeSpan _timeout;

    public ImageSharpImageOptimizer()
        : this(DefaultTimeout)
    {
    }

    public ImageSharpImageOptimizer(TimeSpan timeout)
        : this(new SemaphoreSlim(DefaultMaxConcurrency, DefaultMaxConcurrency), timeout)
    {
    }

    internal ImageSharpImageOptimizer(SemaphoreSlim gate)
        : this(gate, DefaultTimeout)
    {
    }

    internal ImageSharpImageOptimizer(SemaphoreSlim gate, TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        _gate = gate;
        _timeout = timeout;
    }

    public async Task<ImageOptimizationResult> OptimizeAsync(
        byte[] content,
        ImageProfile profile,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(profile);
        // Un perfil mal declarado es un error de programación, no una imagen inválida: se valida antes del filtro de excepciones.
        if (!Enum.IsDefined(profile.Format))
        {
            throw new ArgumentOutOfRangeException(nameof(profile), profile.Format, "Unknown image output format.");
        }

        if (profile.Format is not (ImageOutputFormat.WebpLossless or ImageOutputFormat.Png)
            && profile.Quality is not (>= 1 and <= 100))
        {
            throw new ArgumentException($"The lossy profile '{profile.Name}' needs a quality between 1 and 100.", nameof(profile));
        }

        if (profile.MaxWidth is <= 0)
        {
            throw new ArgumentException($"The profile '{profile.Name}' needs a positive MaxWidth.", nameof(profile));
        }

        await _gate.WaitAsync(cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        try
        {
            return await OptimizeCoreAsync(content, profile, deadline.Token);
        }
        catch (Exception exception) when (IsCorruptContent(exception))
        {
            return ImageOptimizationResult.NotAnImage;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            // Venció el tope de tiempo, no la petición: una imagen que no se procesa a tiempo es, para quien sube, una imagen inválida
            // (cuarentena, no un 500). Si fue la petición la que se canceló, la cancelación sigue saliendo.
            return ImageOptimizationResult.NotAnImage;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<ImageOptimizationResult> OptimizeCoreAsync(
        byte[] content,
        ImageProfile profile,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var format = Image.DetectFormat(DetectOptions, content);
        var input = InputOf(format);
        if (input is ImageInputFormats.None || !profile.Accepts.HasFlag(input))
        {
            return ImageOptimizationResult.NotAnImage;
        }

        var readOptions = new DecoderOptions
        {
            Configuration = Restricted,
            MaxFrames = MaxFrames,
            SkipMetadata = input is ImageInputFormats.Png,
        };
        var info = Image.Identify(readOptions, content);
        if ((long)info.Width * info.Height > MaximumSourcePixels)
        {
            return ImageOptimizationResult.TooLarge;
        }

        // Spec 2026-12-05: la forma se mide en la fuente, antes de decodificar, y no en la salida: reducir a MaxLongSide redondea, y una
        // de 2049×2048 saldría 1024×1024. La orientación EXIF no importa: girar no cambia «cuadrada» ni el lado.
        if (profile.SquareMinSide is { } minSide && (info.Width != info.Height || info.Width < minSide))
        {
            return ImageOptimizationResult.DimensionsNotAllowed;
        }

        // 0 = sin orientación, 1 = arriba a la izquierda: cualquier otra hace que AutoOrient gire o refleje los píxeles.
        var orientation = OrientationOf(info);
        var reoriented = orientation is not (0 or 1);
        // De 5 a 8 la orientación gira 90°: lo que se ve de ancho es el alto de la fuente. La caja se mide ya orientada.
        var turnsQuarter = orientation is >= 5 and <= 8;
        var (orientedWidth, orientedHeight) = turnsQuarter ? (info.Height, info.Width) : (info.Width, info.Height);
        var box = BoxOf(profile);
        var reduce = orientedWidth > box.Width || orientedHeight > box.Height;
        var decodeOptions = reduce
            ? new DecoderOptions
            {
                Configuration = Restricted,
                MaxFrames = MaxFrames,
                SkipMetadata = readOptions.SkipMetadata,
                // TargetSize también amplía lo chico: sólo se pide cuando la imagen realmente pasa de la caja. Dos caminos a propósito:
                // los perfiles sin tope de ancho piden la caja cuadrada de siempre y conservan la fidelidad medida en la spec 2026-12-03
                // (SSIM >= 0,98); el perfil con tope de ancho prioriza memoria y pide el tamaño final exacto, porque con la caja alta
                // (p. ej. 1200×16383) el IDCT del decodificador nunca reduce. La caja sin MaxWidth es cuadrada: no hace falta girarla.
                TargetSize = profile.MaxWidth is null ? box : DecodeTargetSize(info.Width, info.Height, turnsQuarter, box),
                Sampler = KnownResamplers.Lanczos3,
            }
            : readOptions;

        cancellationToken.ThrowIfCancellationRequested();
        // La carga asíncrona recibe el token: el decodificador lo revisa mientras decodifica, así un tope vencido corta el decode lento.
        await using var source = new MemoryStream(content, writable: false);
        using var image = await Image.LoadAsync<Rgba32>(decodeOptions, source, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        image.Mutate(context =>
        {
            context.AutoOrient();
            // Después de AutoOrient: GetCurrentSize ya mide la imagen orientada, que es la que se compara con la caja.
            var current = context.GetCurrentSize();
            if (current.Width > box.Width || current.Height > box.Height)
            {
                context.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max,
                    Size = box,
                    Sampler = KnownResamplers.Lanczos3,
                });
            }

            if (profile.FlattensTransparency)
            {
                // JPEG no tiene alfa: lo transparente se aplana en blanco, no en negro.
                context.BackgroundColor(Color.White);
            }
        });

        // Una foto de celular trae GPS y datos del equipo, y lo optimizado termina en una URL pública: sin EXIF, ICC, XMP ni IPTC.
        image.Metadata.ExifProfile = null;
        image.Metadata.IccProfile = null;
        image.Metadata.XmpProfile = null;
        image.Metadata.IptcProfile = null;

        cancellationToken.ThrowIfCancellationRequested();
        var transparent = profile.Format is ImageOutputFormat.JpegOrPngWhenTransparent && HasTransparency(image);
        var (encoder, mimeType, extension, output) = EncoderFor(profile, transparent);

        await using var stream = new MemoryStream();
        await image.SaveAsync(stream, encoder, cancellationToken);
        var encoded = stream.ToArray();

        // Nunca empeora: si no hubo que reducir ni girar y lo que entró ya está en el formato de salida, se queda con lo que entró
        // (sin metadatos) cuando lo recodificado pesa más. Un JPEG ya optimizado no se recodifica para quedar peor o más pesado.
        if (!reduce && !reoriented && input == output && IsKeepable(info, input, content)
            && ImageMetadataStripper.Strip(content, input) is { } stripped
            && stripped.Length <= encoded.Length)
        {
            return ImageOptimizationResult.Optimized(new OptimizedImage(stripped, mimeType, extension, info.Width, info.Height));
        }

        return ImageOptimizationResult.Optimized(new OptimizedImage(encoded, mimeType, extension, image.Width, image.Height));
    }

    private static (ImageEncoder Encoder, string MimeType, string Extension, ImageInputFormats Output) EncoderFor(
        ImageProfile profile,
        bool transparent) =>
        profile.Format switch
        {
            ImageOutputFormat.WebpLossy => (
                new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, Quality = QualityOf(profile), SkipMetadata = true },
                "image/webp", ".webp", ImageInputFormats.Webp),
            ImageOutputFormat.WebpLossless => (
                new WebpEncoder { FileFormat = WebpFileFormatType.Lossless, SkipMetadata = true },
                "image/webp", ".webp", ImageInputFormats.Webp),
            ImageOutputFormat.Png => (
                new PngEncoder { SkipMetadata = true },
                "image/png", ".png", ImageInputFormats.Png),
            ImageOutputFormat.JpegOrPngWhenTransparent when transparent => (
                new PngEncoder { SkipMetadata = true },
                "image/png", ".png", ImageInputFormats.Png),
            ImageOutputFormat.Jpeg or ImageOutputFormat.JpegOrPngWhenTransparent => (
                new JpegEncoder { Quality = QualityOf(profile), SkipMetadata = true },
                "image/jpeg", ".jpg", ImageInputFormats.Jpeg),
            _ => throw new UnreachableException(),
        };

    // El tamaño que se le pide al decodificador: el final ya ajustado a la caja, en los ejes de la fuente (por eso no depende del giro
    // más que para medir la imagen orientada contra la caja). ImageSharp 3.1.12 sólo reduce un JPEG al decodificar si el resultado
    // reducido cubre los DOS lados del TargetSize: con la caja de un banner (1200×16383) nunca reducía y una foto de 40 MP se
    // materializaba entera.
    internal static Size DecodeTargetSize(int sourceWidth, int sourceHeight, bool turnsQuarter, Size box)
    {
        var (orientedWidth, orientedHeight) = turnsQuarter ? (sourceHeight, sourceWidth) : (sourceWidth, sourceHeight);
        var scale = Math.Min((double)box.Width / orientedWidth, (double)box.Height / orientedHeight);
        return new Size(
            Math.Max(1, (int)Math.Round(sourceWidth * scale)),
            Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    // La caja de salida (ya orientada): MaxWidth (o el lado largo) de ancho por el lado largo de alto. Nunca más ancha que el lado largo.
    private static Size BoxOf(ImageProfile profile) =>
        new(Math.Min(profile.MaxWidth ?? profile.MaxLongSide, profile.MaxLongSide), profile.MaxLongSide);

    // Validado en OptimizeAsync, antes de entrar al filtro de excepciones.
    private static int QualityOf(ImageProfile profile) => profile.Quality!.Value;

    private static ImageInputFormats InputOf(IImageFormat format) => format switch
    {
        JpegFormat => ImageInputFormats.Jpeg,
        PngFormat => ImageInputFormats.Png,
        WebpFormat => ImageInputFormats.Webp,
        _ => ImageInputFormats.None,
    };

    private static ushort OrientationOf(ImageInfo info) =>
        info.Metadata.ExifProfile is { } exif && exif.TryGetValue(ExifTag.Orientation, out var orientation)
            ? orientation.Value
            : (ushort)0;

    // Un JPEG en CMYK o YCCK se recodifica siempre: lo que se publica o va a Meta tiene que ser RGB. Tampoco se conserva uno que no
    // sea baseline o progresivo con Huffman (HasKeepableJpegCoding).
    private static bool IsKeepable(ImageInfo info, ImageInputFormats input, byte[] content) =>
        input is not ImageInputFormats.Jpeg
        || (info.Metadata.GetJpegMetadata().ColorType is not (JpegEncodingColor.Cmyk or JpegEncodingColor.Ycck)
            && HasKeepableJpegCoding(content));

    // Sólo SOF0 (baseline), SOF1 (secuencial extendido) y SOF2 (progresivo), todos con Huffman: los que lee cualquier visor y Meta.
    // Un aritmético (SOF9–SOF11), sin pérdida (SOF3) o jerárquico se recodifica. Recorre los segmentos hasta el primer SOF; si la
    // estructura no es la esperada, falso (se recodifica).
    internal static bool HasKeepableJpegCoding(byte[] content)
    {
        if (content.Length < 4 || content[0] != 0xFF || content[1] != 0xD8)
        {
            return false;
        }

        var position = 2;
        while (position + 3 < content.Length && content[position] == 0xFF)
        {
            var marker = content[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            // SOFn: C0–CF salvo DHT (C4), JPG (C8) y DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return marker is 0xC0 or 0xC1 or 0xC2;
            }

            if (marker == 0xDA)
            {
                return false;
            }

            position += 2 + BinaryPrimitives.ReadUInt16BigEndian(content.AsSpan(position + 2));
        }

        return false;
    }

    private static bool HasTransparency(Image<Rgba32> image)
    {
        var found = false;
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height && !found; y++)
            {
                foreach (var pixel in accessor.GetRowSpan(y))
                {
                    if (pixel.A != byte.MaxValue)
                    {
                        found = true;
                        break;
                    }
                }
            }
        });
        return found;
    }

    // Contenido roto, para quien sube, es la misma imagen inválida. ImageFormatException es la base de UnknownImageFormatException e
    // InvalidImageContentException. NullReferenceException e IndexOutOfRangeException son fallas de datos del decodificador de JPEG de
    // ImageSharp 3.1.12 con bytes dañados que llevan la firma FF D8 FF (la semilla 232 lo reproduce en JpegDecoderCore.ParseStream;
    // commits 78e1bcf03 y 112cc40bd). NotSupportedException, InvalidOperationException y ArgumentException las cubría el compresor de
    // Mensajería. La cancelación y la falta de memoria (InvalidMemoryOperationException es un InvalidOperationException) siguen saliendo.
    private static bool IsCorruptContent(Exception exception) =>
        exception is not InvalidMemoryOperationException
        && exception is ImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException
            or NullReferenceException or IndexOutOfRangeException;
}
