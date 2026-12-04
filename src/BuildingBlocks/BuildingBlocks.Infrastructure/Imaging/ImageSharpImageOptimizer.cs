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

    private readonly SemaphoreSlim _gate;

    public ImageSharpImageOptimizer()
        : this(new SemaphoreSlim(DefaultMaxConcurrency, DefaultMaxConcurrency))
    {
    }

    internal ImageSharpImageOptimizer(SemaphoreSlim gate) => _gate = gate;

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

        if (profile.Format is not ImageOutputFormat.WebpLossless && profile.Quality is not (>= 1 and <= 100))
        {
            throw new ArgumentException($"The lossy profile '{profile.Name}' needs a quality between 1 and 100.", nameof(profile));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await OptimizeCoreAsync(content, profile, cancellationToken);
        }
        catch (Exception exception) when (IsCorruptContent(exception))
        {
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

        var reduce = Math.Max(info.Width, info.Height) > profile.MaxLongSide;
        // 0 = sin orientación, 1 = arriba a la izquierda: cualquier otra hace que AutoOrient gire o refleje los píxeles.
        var reoriented = OrientationOf(info) is not (0 or 1);
        var decodeOptions = reduce
            ? new DecoderOptions
            {
                Configuration = Restricted,
                MaxFrames = MaxFrames,
                SkipMetadata = readOptions.SkipMetadata,
                // TargetSize también amplía lo chico: sólo se pide cuando la imagen realmente pasa del lado máximo.
                TargetSize = new Size(profile.MaxLongSide, profile.MaxLongSide),
                Sampler = KnownResamplers.Lanczos3,
            }
            : readOptions;

        cancellationToken.ThrowIfCancellationRequested();
        using var image = Image.Load<Rgba32>(decodeOptions, content);
        image.Mutate(context =>
        {
            context.AutoOrient();
            if (Math.Max(image.Width, image.Height) > profile.MaxLongSide)
            {
                context.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max,
                    Size = new Size(profile.MaxLongSide, profile.MaxLongSide),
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

        var transparent = profile.Format is ImageOutputFormat.JpegOrPngWhenTransparent && HasTransparency(image);
        var (encoder, mimeType, extension, output) = EncoderFor(profile, transparent);

        await using var stream = new MemoryStream();
        await image.SaveAsync(stream, encoder, cancellationToken);
        var encoded = stream.ToArray();

        // Nunca empeora (spec 2026-12-03): si no hubo que reducir ni girar, se queda con lo que entró (sin metadatos) cuando
        // lo recodificado pesa más, aunque el formato de salida sea otro; sale con su propio tipo y extensión. Un JPEG ya optimizado no
        // se recodifica para quedar peor o más pesado.
        if (!reduce && !reoriented && MayKeepInputFormat(profile, input, output) && IsKeepable(info, input)
            && ImageMetadataStripper.Strip(content, input) is { } stripped
            && stripped.Length <= encoded.Length)
        {
            var (keptMimeType, keptExtension) = MediaTypeOf(input);
            return ImageOptimizationResult.Optimized(new OptimizedImage(stripped, keptMimeType, keptExtension, info.Width, info.Height));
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
            ImageOutputFormat.JpegOrPngWhenTransparent when transparent => (
                new PngEncoder { SkipMetadata = true },
                "image/png", ".png", ImageInputFormats.Png),
            ImageOutputFormat.Jpeg or ImageOutputFormat.JpegOrPngWhenTransparent => (
                new JpegEncoder { Quality = QualityOf(profile), SkipMetadata = true },
                "image/jpeg", ".jpg", ImageInputFormats.Jpeg),
            _ => throw new UnreachableException(),
        };

    // Un perfil WebP guarda cualquiera de los tres formatos: el bucket, la miniatura y el PDF los leen todos. Lo que va a Meta no:
    // WhatsApp sale siempre en JPEG (y aplana la transparencia), y el encabezado de una plantilla acepta JPEG o PNG, nunca WebP.
    private static bool MayKeepInputFormat(ImageProfile profile, ImageInputFormats input, ImageInputFormats output) =>
        input == output
        || profile.Format is ImageOutputFormat.WebpLossy or ImageOutputFormat.WebpLossless
        || (profile.Format is ImageOutputFormat.JpegOrPngWhenTransparent && input is ImageInputFormats.Jpeg or ImageInputFormats.Png);

    private static (string MimeType, string Extension) MediaTypeOf(ImageInputFormats input) => input switch
    {
        ImageInputFormats.Jpeg => ("image/jpeg", ".jpg"),
        ImageInputFormats.Png => ("image/png", ".png"),
        ImageInputFormats.Webp => ("image/webp", ".webp"),
        _ => throw new UnreachableException(),
    };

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

    // Un JPEG en CMYK o YCCK se recodifica siempre: lo que se publica o va a Meta tiene que ser RGB.
    private static bool IsKeepable(ImageInfo info, ImageInputFormats input) =>
        input is not ImageInputFormats.Jpeg
        || info.Metadata.GetJpegMetadata().ColorType is not (JpegEncodingColor.Cmyk or JpegEncodingColor.Ycck);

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
