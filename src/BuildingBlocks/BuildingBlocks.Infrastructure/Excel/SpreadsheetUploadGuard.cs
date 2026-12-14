using System.IO.Compression;

namespace BuildingBlocks.Infrastructure.Excel;

/// <summary>Lo que dice <see cref="SpreadsheetUploadGuard"/> de un archivo subido. Cada módulo lo traduce a su excepción de dominio.</summary>
public enum SpreadsheetUploadVerdict
{
    /// <summary>El archivo está dentro de los topes: se puede abrir con ClosedXML.</summary>
    Ok,

    /// <summary>Pesa más de lo admitido, ya comprimido.</summary>
    TooLarge,

    /// <summary>Descomprimido pesa más de lo admitido (lo declarado o lo que de verdad sale al descomprimir).</summary>
    TooLargeUncompressed,

    /// <summary>No es un zip legible, o trae más entradas de las que tiene un .xlsx.</summary>
    NotASpreadsheet,
}

/// <summary>El archivo ya en memoria, y el veredicto de leerlo hasta el tope. <see cref="Content"/> es <c>null</c> si no es
/// <see cref="SpreadsheetUploadVerdict.Ok"/>.</summary>
public sealed record BufferedSpreadsheet(SpreadsheetUploadVerdict Verdict, MemoryStream? Content);

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: la guardia de un .xlsx subido, que se mide <b>antes</b> de abrirlo con ClosedXML. Un .xlsx de 1 MB
/// comprimido llegó a 1,5 GB al abrirse, así que el tope de lo comprimido (que el cliente declara y por eso se mide leyendo) no basta:
/// también se miden las entradas y lo que de verdad sale al descomprimir. Es la guardia que nació en la carga inicial de WMS
/// (<c>ClosedXmlInitialBalanceSheetReader</c>), extraída para que la usen todos los importadores. No lanza excepciones de módulo: devuelve
/// un <see cref="SpreadsheetUploadVerdict"/> que cada llamador traduce a su código de error.
/// </summary>
public static class SpreadsheetUploadGuard
{
    private const int ChunkSize = 81_920;

    /// <summary>Lee <paramref name="content"/> a memoria, hasta <paramref name="maxCompressedBytes"/> más un byte: el <c>Length</c> de la
    /// petición lo declara el cliente, así que el tope se mide sobre lo que de verdad llega.</summary>
    public static BufferedSpreadsheet Buffer(Stream content, long maxCompressedBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var buffer = new MemoryStream();
        var chunk = new byte[ChunkSize];
        int read;
        while ((read = content.Read(chunk, 0, chunk.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.Length + read > maxCompressedBytes)
            {
                buffer.Dispose();
                return new BufferedSpreadsheet(SpreadsheetUploadVerdict.TooLarge, null);
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        return new BufferedSpreadsheet(SpreadsheetUploadVerdict.Ok, buffer);
    }

    /// <summary>
    /// Dos medidas: los tamaños que declara el directorio central (barato, rechaza lo evidente) y los bytes que de verdad salen al
    /// descomprimir cada parte (los declarados se pueden falsear, y es lo que ClosedXML va a tener que materializar). Deja el cursor
    /// de <paramref name="file"/> en 0, listo para abrirlo.
    /// </summary>
    public static SpreadsheetUploadVerdict EnsureWithinUncompressedLimit(
        MemoryStream file, long maxUncompressedBytes, int maxEntries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        try
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > maxEntries)
            {
                return SpreadsheetUploadVerdict.NotASpreadsheet;
            }

            long declared = 0;
            foreach (var entry in zip.Entries)
            {
                declared += entry.Length;
                if (declared > maxUncompressedBytes)
                {
                    return SpreadsheetUploadVerdict.TooLargeUncompressed;
                }
            }

            long actual = 0;
            var chunk = new byte[ChunkSize];
            foreach (var entry in zip.Entries)
            {
                using var stream = entry.Open();
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    actual += read;
                    if (actual > maxUncompressedBytes)
                    {
                        return SpreadsheetUploadVerdict.TooLargeUncompressed;
                    }
                }
            }

            return SpreadsheetUploadVerdict.Ok;
        }
        catch (InvalidDataException)
        {
            return SpreadsheetUploadVerdict.NotASpreadsheet;
        }
        finally
        {
            file.Position = 0;
        }
    }
}
