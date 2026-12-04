using System.Buffers.Binary;
using BuildingBlocks.Application.Imaging;

namespace BuildingBlocks.Infrastructure.Imaging;

/// <summary>
/// Quita los metadatos de un archivo sin recodificar los píxeles: es lo que permite «nunca empeorar» (spec 2026-12-03, R0) sin
/// dejar el EXIF, el ICC ni el XMP en la URL pública. Recorre los segmentos o bloques del contenedor y copia los que no son
/// metadatos. Devuelve <c>null</c> si la estructura no es la esperada: quien llama se queda con la versión recodificada.
/// </summary>
internal static class ImageMetadataStripper
{
    public static byte[]? Strip(byte[] content, ImageInputFormats format) => format switch
    {
        ImageInputFormats.Jpeg => StripJpeg(content),
        ImageInputFormats.Png => StripPng(content),
        ImageInputFormats.Webp => StripWebp(content),
        _ => null,
    };

    // «JFIF\0», versión (2), unidades (1), densidad (4) y dimensiones de la miniatura (2): la cabecera sin miniatura.
    private const int JfifHeaderLength = 14;

    // «Adobe», versión (2), flags0 (2), flags1 (2) y transformación de color (1).
    private const int AdobeApp14Length = 12;

    // APP1–APP13, APP15 (EXIF, XMP, ICC, IPTC…) y COM salen. APP0 se queda sólo como cabecera JFIF sin miniatura y APP14 sólo como
    // el bloque de Adobe de 12 bytes (dice cómo leer los colores). F0–FD no pasan. Desde SOS en adelante es la imagen comprimida y
    // se copia entera, si no trae metadatos.
    private static byte[]? StripJpeg(byte[] content)
    {
        if (content.Length < 4 || content[0] != 0xFF || content[1] != 0xD8)
        {
            return null;
        }

        using var output = new MemoryStream(content.Length);
        output.Write(content, 0, 2);
        var position = 2;
        var removed = false;
        while (position + 1 < content.Length)
        {
            if (content[position] != 0xFF)
            {
                return null;
            }

            // Bytes de relleno 0xFF antes del marcador.
            while (position + 1 < content.Length && content[position + 1] == 0xFF)
            {
                position++;
            }

            if (position + 1 >= content.Length)
            {
                return null;
            }

            var marker = content[position + 1];
            if (marker == 0xDA)
            {
                // Desde el primer SOS se copia tal cual, así que antes se comprueba que no traiga metadatos: ningún APPn ni COM
                // entre scans y nada después del EOI. Si no, la salida recodificada.
                if (!ScansEndCleanly(content, position))
                {
                    return null;
                }

                output.Write(content, position, content.Length - position);
                return removed ? output.ToArray() : content;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                output.Write(content, position, 2);
                position += 2;
                continue;
            }

            if (position + 4 > content.Length)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(content.AsSpan(position + 2));
            var end = position + 2 + length;
            if (length < 2 || end > content.Length)
            {
                return null;
            }

            var data = content.AsSpan(position + 4, length - 2);
            if (marker is >= 0xF0 and <= 0xFD)
            {
                // JPG0–JPG13, reservados: sin un significado que el quitador conozca, no pasan.
                return null;
            }

            if (marker == 0xE0)
            {
                // APP0 sólo como cabecera JFIF. Si trae miniatura, se recorta (dimensiones en cero y sin sus píxeles); cualquier otro
                // APP0 (una extensión JFXX, con su propia miniatura) se quita.
                if (data.Length >= JfifHeaderLength && data.StartsWith("JFIF\0"u8))
                {
                    if (data.Length == JfifHeaderLength && data[12] == 0 && data[13] == 0)
                    {
                        output.Write(content, position, end - position);
                    }
                    else
                    {
                        output.Write([0xFF, 0xE0, 0x00, JfifHeaderLength + 2]);
                        output.Write(data[..12]);
                        output.Write([0, 0]);
                        removed = true;
                    }
                }
                else
                {
                    removed = true;
                }
            }
            else if (marker == 0xEE)
            {
                // APP14 sólo como el bloque de Adobe de 12 bytes, que dice cómo leer los colores. Uno de Adobe con otro largo no se
                // sabe limpiar sin cambiar los colores (recodifica); uno que no es de Adobe se quita.
                if (data.StartsWith("Adobe"u8))
                {
                    if (data.Length != AdobeApp14Length)
                    {
                        return null;
                    }

                    output.Write(content, position, end - position);
                }
                else
                {
                    removed = true;
                }
            }
            else if (marker is (>= 0xE1 and <= 0xEF) or 0xFE)
            {
                removed = true;
            }
            else
            {
                output.Write(content, position, end - position);
            }

            position = end;
        }

        return null;
    }

    // Recorre desde el primer SOS: los datos de cada scan (donde 0xFF va seguido de 0x00 o de un RSTn), los segmentos entre scans
    // (tablas, otro SOS) y el EOI. Falso si aparece un APPn o un COM, si falta el EOI o si queda algo después de él.
    private static bool ScansEndCleanly(byte[] content, int position)
    {
        while (position + 1 < content.Length)
        {
            var marker = content[position + 1];
            if (marker == 0xD9)
            {
                return position + 2 == content.Length;
            }

            if (marker is (>= 0xE0 and <= 0xEF) or (>= 0xF0 and <= 0xFD) or 0xFE || position + 4 > content.Length)
            {
                return false;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(content.AsSpan(position + 2));
            var end = position + 2 + length;
            if (length < 2 || end > content.Length)
            {
                return false;
            }

            position = end;
            if (marker == 0xDA)
            {
                // Datos del scan hasta el siguiente marcador.
                while (position + 1 < content.Length
                    && (content[position] != 0xFF || content[position + 1] is 0x00 or 0xFF or (>= 0xD0 and <= 0xD7)))
                {
                    position += content[position] == 0xFF && content[position + 1] != 0xFF ? 2 : 1;
                }
            }

            if (position + 1 >= content.Length || content[position] != 0xFF)
            {
                return false;
            }
        }

        return false;
    }

    // Lista de bloques permitidos, no de prohibidos: un bloque privado o que aparezca en una versión nueva de PNG no llega a la URL
    // pública. Son los que dibujan la imagen (cabecera, paleta, datos, transparencia) y los que dicen cómo leer sus colores.
    private static readonly HashSet<string> PngAllowedChunks = ["IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "sRGB", "cHRM"];

    private static byte[]? StripPng(byte[] content)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (content.Length < signature.Length || !content.AsSpan(0, signature.Length).SequenceEqual(signature))
        {
            return null;
        }

        using var output = new MemoryStream(content.Length);
        output.Write(content, 0, signature.Length);
        var position = signature.Length;
        var removed = false;
        while (position + 12 <= content.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(content.AsSpan(position));
            if (length < 0 || position + 12L + length > content.Length)
            {
                return null;
            }

            var type = System.Text.Encoding.ASCII.GetString(content, position + 4, 4);
            var size = 12 + length;
            // Un PNG animado (APNG) nunca se publica tal cual: el motor sólo decodifica el primer frame.
            if (type == "acTL")
            {
                return null;
            }

            if (PngAllowedChunks.Contains(type))
            {
                output.Write(content, position, size);
            }
            else
            {
                removed = true;
            }

            position += size;
            if (type == "IEND")
            {
                // Lo que venga después del IEND tampoco se copia.
                return removed || position != content.Length ? output.ToArray() : content;
            }
        }

        return null;
    }

    private const byte VP8XIccFlag = 0x20;
    private const byte VP8XExifFlag = 0x08;
    private const byte VP8XXmpFlag = 0x04;

    // Lista de permitidos, como en PNG: sólo los bloques de imagen. ANIM y ANMF están en la lista para nombrarlos, pero una animación
    // da null más abajo.
    private static readonly HashSet<string> WebpAllowedChunks = new(StringComparer.Ordinal)
    {
        "VP8 ", "VP8L", "VP8X", "ALPH", "ANIM", "ANMF",
    };

    // Todo bloque fuera de la lista (ICCP, EXIF, XMP, uno privado o desconocido) sale, y las banderas de ICC, EXIF y XMP del
    // encabezado VP8X se apagan para que el archivo siga siendo válido.
    private static byte[]? StripWebp(byte[] content)
    {
        if (content.Length < 20
            || !content.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !content.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            return null;
        }

        using var output = new MemoryStream(content.Length);
        output.Write(content, 0, 12);
        var position = 12;
        var removed = false;
        var vp8xFlagsAt = -1;
        while (position + 8 <= content.Length)
        {
            var fourCc = System.Text.Encoding.ASCII.GetString(content, position, 4);
            var length = BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(position + 4));
            var size = 8L + length + (length & 1);
            if (length < 0 || position + size > content.Length)
            {
                return null;
            }

            // Una animación nunca se publica tal cual: el motor sólo decodifica el primer frame.
            if (fourCc is "ANIM" or "ANMF")
            {
                return null;
            }

            if (!WebpAllowedChunks.Contains(fourCc))
            {
                removed = true;
            }
            else
            {
                if (fourCc == "VP8X")
                {
                    vp8xFlagsAt = (int)output.Position + 8;
                }

                output.Write(content, position, (int)size);
            }

            position += (int)size;
        }

        if (position != content.Length)
        {
            return null;
        }

        if (!removed)
        {
            return content;
        }

        var stripped = output.ToArray();
        if (vp8xFlagsAt >= 0)
        {
            stripped[vp8xFlagsAt] &= unchecked((byte)~(VP8XIccFlag | VP8XExifFlag | VP8XXmpFlag));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(stripped.AsSpan(4), (uint)(stripped.Length - 8));
        return stripped;
    }
}
