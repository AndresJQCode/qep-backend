using System.IO.Compression;
using ClosedXML.Excel;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Excel;

namespace Modules.Customers.UnitTests.Excel;

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: el importador de clientes no le entrega a ClosedXML nada que no haya medido antes. Un .xlsx de 1 MB
/// comprimido puede ocupar más de 1,5 GB al abrirse; con un solo pod, eso tumba a todas las empresas.
/// </summary>
public sealed class ClosedXmlCustomerImporterLimitsTests
{
    private const int MaxRows = 10_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un libro con las trece cabeceras y, por cada <c>true</c>, una fila con datos (<c>false</c> es una fila en blanco).</summary>
    private static MemoryStream Workbook(params bool[] dataRows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Clientes");
        for (var column = 0; column < CustomerImportColumns.Ordered.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = CustomerImportColumns.Ordered[column];
        }

        var nameColumn = CustomerImportColumns.Ordered.ToList().IndexOf(CustomerImportColumns.Name) + 1;
        for (var index = 0; index < dataRows.Length; index++)
        {
            if (dataRows[index])
            {
                sheet.Cell(index + 2, nameColumn).Value = $"Cliente {index}";
            }
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    // Tarjeta gXTzsqKn, caso 3: un archivo con más filas con datos que el tope se marca y no entrega ninguna fila (el handler lo rechaza
    // antes de validar nada); las filas en blanco entre los datos no cuentan.
    [Fact]
    public void ReadingStopsAfterMaxRowsAndFlagsTheFile()
    {
        var file = new ClosedXmlCustomerImporter().Parse(
            Workbook(true, true, false, true, true, true, true, true, true, true, true, true, false), maxRows: 3, Ct);

        Assert.True(file.ExceedsRowLimit);
        Assert.True(file.HasExpectedColumns);
        Assert.Empty(file.Rows);
    }

    [Fact]
    public void BlankRowsDoNotCountTowardsTheLimit()
    {
        var file = new ClosedXmlCustomerImporter().Parse(
            Workbook(true, false, false, true, false, false, true, false), maxRows: 3, Ct);

        Assert.False(file.ExceedsRowLimit);
        Assert.Equal([2, 5, 8], file.Rows.Select(row => row.RowNumber));
    }

    // Una celda suelta en la última fila de la hoja: se rechaza sin recorrerla (un millón de filas para encontrar tres con datos).
    [Fact]
    public void ASheetWhoseLastUsedRowIsFarBelowTheLimitIsFlaggedWithoutReadingIt()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Clientes");
        for (var column = 0; column < CustomerImportColumns.Ordered.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = CustomerImportColumns.Ordered[column];
        }

        sheet.Cell(2, CustomerImportColumns.Ordered.ToList().IndexOf(CustomerImportColumns.Name) + 1).Value = "Cliente 1";
        sheet.Cell(1_048_576, CustomerImportColumns.Ordered.Count + 2).Value = "olvidado";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var file = new ClosedXmlCustomerImporter().Parse(stream, maxRows: 3, Ct);

        Assert.True(file.ExceedsRowLimit);
        Assert.True(file.HasExpectedColumns);
        Assert.Empty(file.Rows);
    }

    [Fact]
    public void AFileWithExactlyMaxRowsIsNotFlagged()
    {
        var file = new ClosedXmlCustomerImporter().Parse(Workbook(true, true, true), maxRows: 3, Ct);

        Assert.False(file.ExceedsRowLimit);
        Assert.Equal(3, file.Rows.Count);
    }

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

    // Comprime a unos pocos KB, pero descomprimido pasa el tope de 40 MB: se rechaza sin abrir el libro.
    [Fact]
    public void AnInflatedWorkbookIsRejectedAsTooLargeBeforeOpeningIt()
    {
        var file = ZipWithOneEntry(41 * 1024 * 1024);
        Assert.True(file.Length < 1024 * 1024, "the fixture must be small compressed");

        var error = Assert.Throws<CustomersDomainException>(() => new ClosedXmlCustomerImporter().Parse(new MemoryStream(file), MaxRows, Ct));

        Assert.Equal("customers.import.file_too_large", error.Code);
    }

    [Fact]
    public void AnUploadOverTheCompressedLimitIsRejectedAsTooLarge()
    {
        var error = Assert.Throws<CustomersDomainException>(
            () => new ClosedXmlCustomerImporter().Parse(new MemoryStream(new byte[(10 * 1024 * 1024) + 1]), MaxRows, Ct));

        Assert.Equal("customers.import.file_too_large", error.Code);
    }

    // Un zip con más entradas de las que tiene un .xlsx no es una hoja: queda como cualquier archivo que no sirve («sin las columnas»).
    [Fact]
    public void AZipWithTooManyEntriesIsNotAWorkbook()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index <= 100; index++)
            {
                zip.CreateEntry($"xl/part{index}.xml");
            }
        }

        var file = new ClosedXmlCustomerImporter().Parse(new MemoryStream(stream.ToArray()), MaxRows, Ct);

        Assert.False(file.HasExpectedColumns);
    }
}
