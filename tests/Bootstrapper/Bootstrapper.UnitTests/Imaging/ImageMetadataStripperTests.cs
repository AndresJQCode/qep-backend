using System.Buffers.Binary;
using System.Text;
using BuildingBlocks.Application.Imaging;
using BuildingBlocks.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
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

    private static byte[] Jpeg() => Encode(new JpegEncoder());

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
