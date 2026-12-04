using System.Buffers.Binary;
using System.Text;
using BuildingBlocks.Application.Imaging;
using BuildingBlocks.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace Bootstrapper.UnitTests.Imaging;

/// <summary>
/// El camino «nunca empeora» publica el archivo original sin recodificar: lo que el quitador de metadatos deje pasar termina en la
/// URL pública. Ante cualquier cosa que no sabe limpiar, devuelve <c>null</c> y se publica la versión recodificada.
/// </summary>
public sealed class ImageMetadataStripperTests
{
    private static readonly byte[] Secret = Encoding.ASCII.GetBytes("GPS-SECRET-4.6097N");

    // Un APP1 (EXIF con GPS) pegado después del EOI pasaba tal cual: se copiaba todo lo que venía después del SOS.
    [Fact]
    public void AJpegWithDataAfterTheEndOfImageIsNotKept()
    {
        var jpeg = Jpeg();
        byte[] app1 = [0xFF, 0xE1, 0x00, (byte)(2 + Secret.Length), .. Secret];

        var stripped = ImageMetadataStripper.Strip([.. jpeg, .. app1], ImageInputFormats.Jpeg);

        Assert.Null(stripped);
    }

    // Un APPn o un COM después del primer SOS (como los que puede traer un JPEG progresivo entre scans) tampoco se copia. ImageSharp
    // 3.1 no codifica progresivo: el segmento va entre los datos del scan y el EOI, que es el mismo caso para el recorrido.
    [Theory]
    [InlineData(0xFE)]
    [InlineData(0xE1)]
    public void AJpegWithAMetadataSegmentAfterTheFirstScanIsNotKept(byte marker)
    {
        var jpeg = Jpeg();
        Assert.Equal([0xFF, 0xD9], jpeg[^2..]);
        byte[] segment = [0xFF, marker, 0x00, (byte)(2 + Secret.Length), .. Secret];

        var stripped = ImageMetadataStripper.Strip([.. jpeg[..^2], .. segment, 0xFF, 0xD9], ImageInputFormats.Jpeg);

        Assert.Null(stripped);
    }

    // Revisión final: APP0 pasaba entero, y un JFIF puede traer una miniatura (aquí 2×3 píxeles RGB con el secreto). Se recorta: queda
    // la cabecera JFIF sin miniatura.
    [Fact]
    public void AJfifThumbnailIsCroppedFromApp0()
    {
        var jpeg = Jpeg();
        byte[] jfif = [.. "JFIF\0"u8, 1, 2, 0, 0, 1, 0, 1, 2, 3, .. Secret];
        byte[] app0 = [0xFF, 0xE0, 0x00, (byte)(2 + jfif.Length), .. jfif];

        var stripped = ImageMetadataStripper.Strip([.. jpeg[..2], .. app0, .. jpeg[2..]], ImageInputFormats.Jpeg);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
        byte[] croppedJfif = [0xFF, 0xE0, 0x00, 16, .. "JFIF\0"u8, 1, 2, 0, 0, 1, 0, 1, 0, 0];
        Assert.Equal(croppedJfif, stripped[2..20]);
        using var decoded = Image.Load<Rgba32>(stripped);
        Assert.Equal((40, 30), (decoded.Width, decoded.Height));
    }

    // Un APP0 que no es JFIF (una extensión JFXX, que lleva su propia miniatura) no pasa.
    [Fact]
    public void AnApp0ThatIsNotJfifIsRemoved()
    {
        var jpeg = Jpeg();
        byte[] jfxx = [.. "JFXX\0"u8, 0x13, .. Secret];
        byte[] app0 = [0xFF, 0xE0, 0x00, (byte)(2 + jfxx.Length), .. jfxx];

        var stripped = ImageMetadataStripper.Strip([.. jpeg[..2], .. app0, .. jpeg[2..]], ImageInputFormats.Jpeg);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
        Assert.Equal(-1, stripped.AsSpan().IndexOf("JFXX"u8));
    }

    // APP14 sólo pasa si es el Adobe de 12 bytes (dice cómo leer los colores). Uno de Adobe con datos de más no se sabe limpiar:
    // se recodifica; uno que no es de Adobe se quita.
    [Fact]
    public void AnAdobeApp14WithExtraBytesIsNotKept()
    {
        var jpeg = Jpeg();
        byte[] adobe = [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, 1, .. Secret];
        byte[] app14 = [0xFF, 0xEE, 0x00, (byte)(2 + adobe.Length), .. adobe];

        Assert.Null(ImageMetadataStripper.Strip([.. jpeg[..2], .. app14, .. jpeg[2..]], ImageInputFormats.Jpeg));
    }

    [Fact]
    public void AnApp14ThatIsNotAdobeIsRemoved()
    {
        var jpeg = Jpeg();
        byte[] app14 = [0xFF, 0xEE, 0x00, (byte)(2 + Secret.Length), .. Secret];

        var stripped = ImageMetadataStripper.Strip([.. jpeg[..2], .. app14, .. jpeg[2..]], ImageInputFormats.Jpeg);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
    }

    [Fact]
    public void AnAdobeApp14OfTwelveBytesIsKept()
    {
        var jpeg = Jpeg();
        byte[] app14 = [0xFF, 0xEE, 0x00, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 1];
        byte[] withAdobe = [.. jpeg[..2], .. app14, .. jpeg[2..]];

        Assert.Equal(withAdobe, ImageMetadataStripper.Strip(withAdobe, ImageInputFormats.Jpeg));
    }

    // Los marcadores F0 a FD (JPG0–JPG13, reservados) no tienen un significado que el quitador conozca: no pasan, ni antes ni después
    // del primer scan.
    [Theory]
    [InlineData(0xF0)]
    [InlineData(0xF7)]
    [InlineData(0xFD)]
    public void AJpegWithAnUnknownMarkerIsNotKept(byte marker)
    {
        var jpeg = Jpeg();
        byte[] segment = [0xFF, marker, 0x00, (byte)(2 + Secret.Length), .. Secret];

        Assert.Null(ImageMetadataStripper.Strip([.. jpeg[..2], .. segment, .. jpeg[2..]], ImageInputFormats.Jpeg));
        Assert.Null(ImageMetadataStripper.Strip([.. jpeg[..^2], .. segment, 0xFF, 0xD9], ImageInputFormats.Jpeg));
    }

    [Fact]
    public void AJpegWithoutMetadataIsKeptAsIs()
    {
        var jpeg = Jpeg();

        Assert.Equal(jpeg, ImageMetadataStripper.Strip(jpeg, ImageInputFormats.Jpeg));
    }

    // Lista de bloques permitidos, no de prohibidos: un bloque privado o desconocido (aquí «prVt») no llega a la URL pública.
    [Fact]
    public void APngKeepsOnlyTheAllowedChunks()
    {
        var png = Encode(new PngEncoder());
        var withPrivate = InsertAfterIhdr(png, "prVt", Secret);

        var stripped = ImageMetadataStripper.Strip(withPrivate, ImageInputFormats.Png);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
        string[] allowed = ["IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "sRGB", "cHRM"];
        Assert.All(ChunkTypesOf(stripped), type => Assert.Contains(type, allowed));
        using var decoded = Image.Load<Rgba32>(stripped);
        Assert.Equal((40, 30), (decoded.Width, decoded.Height));
    }

    // Un PNG animado (bloque acTL) nunca se publica tal cual: el motor sólo decodifica el primer frame.
    [Fact]
    public void AnAnimatedPngIsNotKept()
    {
        var png = InsertAfterIhdr(Encode(new PngEncoder()), "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);

        Assert.Null(ImageMetadataStripper.Strip(png, ImageInputFormats.Png));
    }

    // También en WebP la lista es de permitidos (VP8, VP8L, VP8X, ALPH, ANIM, ANMF): un bloque privado o desconocido no se copia.
    [Theory]
    [InlineData(WebpFileFormatType.Lossy)]
    [InlineData(WebpFileFormatType.Lossless)]
    public void AWebpKeepsOnlyTheAllowedChunks(WebpFileFormatType format)
    {
        var webp = Encode(new WebpEncoder { FileFormat = format });
        var withPrivate = AppendRiffChunk(webp, "prVt", Secret);

        var stripped = ImageMetadataStripper.Strip(withPrivate, ImageInputFormats.Webp);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
        string[] allowed = ["VP8 ", "VP8L", "VP8X", "ALPH", "ANIM", "ANMF"];
        Assert.All(RiffChunkTypesOf(stripped), type => Assert.Contains(type, allowed));
        Assert.Equal((uint)(stripped.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(stripped.AsSpan(4)));
        using var decoded = Image.Load<Rgba32>(stripped);
        Assert.Equal((40, 30), (decoded.Width, decoded.Height));
    }

    // El EXIF sale y su bandera del VP8X se apaga, para que el archivo no anuncie un bloque que ya no tiene.
    [Fact]
    public void AWebpLosesItsExifAndTheVp8xFlag()
    {
        using var image = new Image<Rgba32>(40, 30, new Rgba32(10, 120, 200, 255));
        image.Metadata.ExifProfile = new SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifProfile();
        image.Metadata.ExifProfile.SetValue(SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifTag.Make, "GPS-SECRET-4.6097N");
        using var stream = new MemoryStream();
        image.Save(stream, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy });
        var webp = stream.ToArray();
        Assert.Contains("EXIF", RiffChunkTypesOf(webp));

        var stripped = ImageMetadataStripper.Strip(webp, ImageInputFormats.Webp);

        Assert.NotNull(stripped);
        Assert.Equal(-1, stripped.AsSpan().IndexOf(Secret));
        Assert.DoesNotContain("EXIF", RiffChunkTypesOf(stripped));
        Assert.Equal("VP8X", RiffChunkTypesOf(stripped)[0]);
        Assert.Equal(0, stripped[20] & 0x08);
        Assert.Null(Image.Identify(stripped).Metadata.ExifProfile);
    }

    // Una animación (ANIM/ANMF) nunca se publica tal cual: el motor sólo decodifica el primer frame.
    [Fact]
    public void AnAnimatedWebpIsNotKept()
    {
        var webp = AppendRiffChunk(Encode(new WebpEncoder()), "ANIM", [0, 0, 0, 0, 0, 0]);

        Assert.Null(ImageMetadataStripper.Strip(webp, ImageInputFormats.Webp));
    }

    private static byte[] Jpeg() => Encode(new JpegEncoder());

    private static byte[] AppendRiffChunk(byte[] webp, string fourCc, byte[] data)
    {
        var padded = data.Length + (data.Length & 1);
        var chunk = new byte[8 + padded];
        Encoding.ASCII.GetBytes(fourCc).CopyTo(chunk, 0);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), data.Length);
        data.CopyTo(chunk, 8);
        byte[] result = [.. webp, .. chunk];
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    private static List<string> RiffChunkTypesOf(byte[] webp)
    {
        var types = new List<string>();
        var position = 12;
        while (position + 8 <= webp.Length)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(webp.AsSpan(position + 4));
            types.Add(Encoding.ASCII.GetString(webp, position, 4));
            position += 8 + length + (length & 1);
        }

        return types;
    }

    private static byte[] Encode(SixLabors.ImageSharp.Formats.ImageEncoder encoder)
    {
        using var image = new Image<Rgba32>(40, 30);
        for (var y = 0; y < 30; y++)
        {
            for (var x = 0; x < 40; x++)
            {
                image[x, y] = new Rgba32((byte)(x * 31 ^ y * 17), (byte)(x * 7 + y * 13), (byte)(x ^ y), 255);
            }
        }

        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] InsertAfterIhdr(byte[] png, string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        const int AfterIhdr = 8 + 25;
        return [.. png[..AfterIhdr], .. chunk, .. png[AfterIhdr..]];
    }

    private static List<string> ChunkTypesOf(byte[] png)
    {
        var types = new List<string>();
        var position = 8;
        while (position + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
            types.Add(Encoding.ASCII.GetString(png, position + 4, 4));
            position += 12 + length;
        }

        return types;
    }
}
