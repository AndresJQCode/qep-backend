using System.IO.Compression;
using BuildingBlocks.Infrastructure.Excel;
using ClosedXML.Excel;

namespace Modules.Customers.UnitTests.Excel;

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: la guardia que mide un .xlsx subido antes de abrirlo con ClosedXML. <c>BuildingBlocks.Infrastructure</c> no
/// tiene proyecto de pruebas propio; estas viven acá, en el primer módulo que la usa después de WMS (cuyas pruebas de
/// <c>ClosedXmlInitialBalanceSheetReader</c> la ejercen por el lector).
/// </summary>
public sealed class SpreadsheetUploadGuardTests
{
    private const long MaxUncompressed = 1024 * 1024;
    private const int MaxEntries = 100;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] ZipWithOneEntry(int entryBytes)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.SmallestSize);
            using var writer = entry.Open();
            writer.Write(new byte[entryBytes]);
        }

        return stream.ToArray();
    }

    private static SpreadsheetUploadVerdict Measure(byte[] file)
    {
        using var stream = new MemoryStream(file);
        var buffered = SpreadsheetUploadGuard.Buffer(stream, file.Length + 1, Ct);
        Assert.Equal(SpreadsheetUploadVerdict.Ok, buffered.Verdict);
        using var content = buffered.Content!;
        return SpreadsheetUploadGuard.EnsureWithinUncompressedLimit(content, MaxUncompressed, MaxEntries, Ct);
    }

    // Diez filas de hoja por cada fila con datos del tope, sin contar el encabezado.
    [Fact]
    public void ASheetSpanningMoreThanTenRowsPerDataRowIsTooLong()
    {
        Assert.True(SpreadsheetUploadGuard.SpansTooManyRows(lastRowUsed: 22, maxRows: 2));
        Assert.False(SpreadsheetUploadGuard.SpansTooManyRows(21, 2));
        Assert.True(SpreadsheetUploadGuard.SpansTooManyRows(1_048_576, 1000));
    }

    // El zip declara (y tiene) más de lo que cabe descomprimido: comprime a unos pocos KB.
    [Fact]
    public void AZipThatInflatesPastTheLimitIsTooLarge() =>
        Assert.Equal(SpreadsheetUploadVerdict.TooLargeUncompressed, Measure(ZipWithOneEntry((int)MaxUncompressed + 1024)));

    [Fact]
    public void AZipWithTooManyEntriesIsNotASpreadsheet()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index <= MaxEntries; index++)
            {
                zip.CreateEntry($"xl/part{index}.xml");
            }
        }

        Assert.Equal(SpreadsheetUploadVerdict.NotASpreadsheet, Measure(stream.ToArray()));
    }

    [Fact]
    public void ABytesStreamThatIsNotAZipIsNotASpreadsheet() =>
        Assert.Equal(SpreadsheetUploadVerdict.NotASpreadsheet, Measure("esto no es un xlsx"u8.ToArray()));

    [Fact]
    public void AnUploadOverTheCompressedLimitIsTooLargeWithoutBeingKept()
    {
        using var stream = new MemoryStream(new byte[2048]);

        var buffered = SpreadsheetUploadGuard.Buffer(stream, 2047, Ct);

        Assert.Equal(SpreadsheetUploadVerdict.TooLarge, buffered.Verdict);
        Assert.Null(buffered.Content);
    }

    [Fact]
    public void ARealWorkbookPasses()
    {
        using var workbook = new XLWorkbook();
        workbook.Worksheets.Add("Hoja").Cell(1, 1).Value = "Nombre";
        using var saved = new MemoryStream();
        workbook.SaveAs(saved);

        Assert.Equal(SpreadsheetUploadVerdict.Ok, Measure(saved.ToArray()));
    }

    [Fact]
    public void TheMeasuredFileIsLeftAtTheStartSoItCanBeOpened()
    {
        using var workbook = new XLWorkbook();
        workbook.Worksheets.Add("Hoja").Cell(1, 1).Value = "Nombre";
        using var saved = new MemoryStream();
        workbook.SaveAs(saved);
        using var stream = new MemoryStream(saved.ToArray());
        using var content = SpreadsheetUploadGuard.Buffer(stream, long.MaxValue, Ct).Content!;

        Assert.Equal(SpreadsheetUploadVerdict.Ok, SpreadsheetUploadGuard.EnsureWithinUncompressedLimit(content, MaxUncompressed, MaxEntries, Ct));

        using var reopened = new XLWorkbook(content);
        Assert.Equal("Nombre", reopened.Worksheets.First().Cell(1, 1).GetString());
    }
}
