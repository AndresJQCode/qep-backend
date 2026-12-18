using System.IO.Compression;
using ClosedXML.Excel;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Excel;
using Modules.Tenancy.Application;

namespace Modules.Catalog.UnitTests;

/// <summary>
/// El lector del Excel de productos (tarjeta 549): sólo parseo estructural. Ubica las columnas por su encabezado y devuelve el texto
/// crudo de cada celda; las reglas del negocio viven en Application.
/// </summary>
public sealed class ClosedXmlProductImporterTests
{
    private static ExcelProductSheet Read(byte[] workbook, int maxRows = ProductSheetColumns.MaxRows) =>
        new ClosedXmlProductImporter().Read(new MemoryStream(workbook), maxRows, CancellationToken.None);

    private static CatalogDomainException Reject(byte[] workbook) =>
        Assert.Throws<CatalogDomainException>(() => Read(workbook));

    // Un libro con la primera hoja armada a mano: la primera fila son los encabezados.
    private static byte[] Workbook(string[] headers, params string?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Productos");
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
        }

        for (var row = 0; row < rows.Length; row++)
        {
            for (var column = 0; column < rows[row].Length; column++)
            {
                if (rows[row][column] is { } text)
                {
                    sheet.Cell(row + 2, column + 1).Value = text;
                }
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    [Fact]
    public void ReadsAnExportedWorkbookRowByRow()
    {
        var exported = new ClosedXmlProductExportBuilder().Build(
            [
                new ProductExportRow(
                    "VEL-001", "7701234567890", "Vela de soja", null, "Aroma a lavanda", true,
                    new Dictionary<string, decimal> { ["COP"] = 45_000m, ["USD"] = 12.5m }, "IVA 19%",
                    [new ProductExportScale(1, 9, 10m), new ProductExportScale(10, 19, 7.5m)]),
                new ProductExportRow(
                    "CAM-S", null, "Camiseta", "Camiseta – S", null, false,
                    new Dictionary<string, decimal> { ["COP"] = 30_000m }, null, [new ProductExportScale(10, 19, 5m)], TracksInventory: false),
            ],
            [Currencies.Get("COP"), Currencies.Get("USD")]);

        var sheet = Read(exported);

        Assert.Equal(["COP", "USD"], sheet.Currencies);
        Assert.Equal([new ProductDiscountRange(1, 9), new ProductDiscountRange(10, 19)], sheet.DiscountRanges);
        Assert.Equal([2, 3], sheet.Rows.Select(row => row.RowNumber));

        var first = sheet.Rows[0];
        Assert.Equal("VEL-001", first.Code);
        Assert.Equal("7701234567890", first.Barcode);
        Assert.Equal("Vela de soja", first.Name);
        Assert.Null(first.Variant);
        Assert.Equal("Aroma a lavanda", first.Description);
        Assert.Equal("Activo", first.Status);
        Assert.Equal("IVA 19%", first.TaxRate);
        Assert.Equal("Sí", first.TracksInventory);
        Assert.Equal("45000", first.Prices["COP"]);
        Assert.Equal("12.5", first.Prices["USD"]);
        Assert.Equal("10", first.Discounts[new ProductDiscountRange(1, 9)]);
        Assert.Equal("7.5", first.Discounts[new ProductDiscountRange(10, 19)]);

        var second = sheet.Rows[1];
        Assert.Equal("Camiseta – S", second.Variant);
        Assert.Equal("Inactivo", second.Status);
        Assert.Equal("No", second.TracksInventory);
        Assert.Null(second.Prices["USD"]);
        Assert.Null(second.Discounts[new ProductDiscountRange(1, 9)]);
        Assert.Equal("5", second.Discounts[new ProductDiscountRange(10, 19)]);
    }

    [Fact]
    public void ReportsWhichOptionalColumnsCame()
    {
        var onlyTheRequired = Read(Workbook(["Código", "Producto", "Precio base COP"], ["A-1", "Vela", "1000"]));

        Assert.False(onlyTheRequired.HasBarcode);
        Assert.False(onlyTheRequired.HasVariant);
        Assert.False(onlyTheRequired.HasDescription);
        Assert.False(onlyTheRequired.HasStatus);
        Assert.False(onlyTheRequired.HasTaxRate);
        Assert.False(onlyTheRequired.HasTracksInventory);
        Assert.Empty(onlyTheRequired.DiscountRanges);
        Assert.Equal("1000", Assert.Single(onlyTheRequired.Rows).Prices["COP"]);

        var withSome = Read(Workbook(
            ["código", " PRODUCTO ", "Precio base cop", "Estado", "Descripción"], ["A-1", "Vela", "1000", "Activo", null]));

        Assert.True(withSome.HasStatus);
        Assert.True(withSome.HasDescription);
        Assert.False(withSome.HasBarcode);
        Assert.Equal(["COP"], withSome.Currencies);
        // Con la columna presente y la celda vacía la fila trae null: no es lo mismo que no traer la columna.
        Assert.Null(withSome.Rows[0].Description);
    }

    [Fact]
    public void IgnoresColumnsItDoesNotKnow()
    {
        var sheet = Read(Workbook(["Código", "Notas", "Producto", "Precio base COP"], ["A-1", "revisar", "Vela", "1000"]));

        var row = Assert.Single(sheet.Rows);
        Assert.Equal("A-1", row.Code);
        Assert.Equal("Vela", row.Name);
    }

    [Fact]
    public void SkipsBlankRows()
    {
        var sheet = Read(Workbook(
            ["Código", "Producto", "Precio base COP"],
            ["A-1", "Vela", "1000"],
            [null, null, null],
            ["A-2", "Jabón", "2000"]));

        // La fila 3 está en blanco: no se reporta, pero la siguiente conserva su número real del Excel.
        Assert.Equal([2, 4], sheet.Rows.Select(row => row.RowNumber));
    }

    [Fact]
    public void StopsReadingOneRowPastTheLimit()
    {
        var sheet = Read(
            Workbook(["Código", "Producto", "Precio base COP"], ["A-1", "a", "1"], ["A-2", "b", "1"], ["A-3", "c", "1"]),
            maxRows: 2);

        Assert.Equal(3, sheet.Rows.Count);
    }

    // Una celda suelta en la última fila de la hoja obligaría a recorrer un millón de filas para encontrar a lo sumo `maxRows` con datos:
    // el archivo se rechaza entero, con el código de «demasiadas filas», y no se lee a medias.
    [Fact]
    public void RejectsASheetWhoseLastUsedRowIsFarBelowTheRowLimit()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Productos");
        sheet.Cell(1, 1).Value = "Código";
        sheet.Cell(1, 2).Value = "Producto";
        sheet.Cell(1, 3).Value = "Precio base COP";
        sheet.Cell(1, 4).Value = "Notas";
        sheet.Cell(2, 1).Value = "A-1";
        sheet.Cell(2, 2).Value = "Vela";
        sheet.Cell(2, 3).Value = "1000";
        sheet.Cell(1_048_576, 4).Value = "olvidado";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        Assert.Equal("catalog.import.too_many_rows", Reject(stream.ToArray()).Code);
    }

    // El borde: con maxRows 2 se admiten hojas hasta la fila 21 (diez filas de hoja por cada fila con datos del tope).
    [Fact]
    public void AcceptsBlankRowsWithinTheAllowance()
    {
        var rows = new string?[20][];
        rows[0] = ["A-1", "Vela", "1000"];
        rows[19] = ["A-2", "Jabón", "2000"];
        for (var index = 1; index < 19; index++)
        {
            rows[index] = [null, null, null];
        }

        var sheet = Read(Workbook(["Código", "Producto", "Precio base COP"], rows), maxRows: 2);

        Assert.Equal([2, 21], sheet.Rows.Select(row => row.RowNumber));
    }

    [Fact]
    public void RejectsAWorkbookWithoutCodeOrName()
    {
        Assert.Equal(
            "catalog.import.header_mismatch",
            Reject(Workbook(["Barras", "Precio base COP"], ["A-1", "1000"])).Code);
    }

    [Fact]
    public void RejectsAWorkbookWithoutAnyBasePrice()
    {
        Assert.Equal(
            "catalog.import.header_mismatch",
            Reject(Workbook(["Código", "Producto", "Descuento 1-9 (%)"], ["A-1", "Vela", "10"])).Code);
    }

    [Fact]
    public void RejectsAnUnsupportedCurrency()
    {
        Assert.Equal(
            "catalog.import.header_mismatch",
            Reject(Workbook(["Código", "Producto", "Precio base COP", "Precio base XYZ"], ["A-1", "Vela", "1", "1"])).Code);
    }

    [Fact]
    public void RejectsARepeatedRecognizedHeader()
    {
        // Dos precios para la misma moneda no tienen ganador honesto, escritos igual o con otras mayúsculas.
        string[][] repeated =
        [
            ["Código", "Producto", "Precio base COP", "Código"],
            ["Código", "Producto", "Precio base COP", "precio base cop"],
            ["Código", "Producto", "Precio base COP", "Descuento 1-9 (%)", "Descuento 1-9 (%)"],
        ];

        foreach (var headers in repeated)
        {
            Assert.Equal("catalog.import.header_mismatch", Reject(Workbook(headers, new string?[headers.Length])).Code);
        }
    }

    [Theory]
    [InlineData("Descuento 9-1 (%)")]
    [InlineData("Descuento mayorista")]
    public void RejectsADiscountWithAMalformedRange(string header)
    {
        Assert.Equal(
            "catalog.import.header_mismatch",
            Reject(Workbook(["Código", "Producto", "Precio base COP", header], ["A-1", "Vela", "1", "10"])).Code);
    }

    [Fact]
    public void RejectsBytesThatAreNotAWorkbook()
    {
        Assert.Equal("catalog.import.unreadable", Reject("esto no es un libro de Excel"u8.ToArray()).Code);
    }

    [Fact]
    public void RejectsAFileOverTheCompressedLimit()
    {
        var oversized = new byte[(int)ProductSheetColumns.MaxSizeInBytes + 1];

        Assert.Equal("catalog.import.too_large", Reject(oversized).Code);
    }

    [Fact]
    public void RejectsAZipThatGrowsOverTheUncompressedLimit()
    {
        // Ceros: comprimen a unos pocos KB y ocupan más de 40 MB al abrirse, como un archivo hecho para tumbar el servidor.
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
            var zeros = new byte[1024 * 1024];
            for (var megabyte = 0; megabyte < 41; megabyte++)
            {
                entry.Write(zeros);
            }
        }

        var bomb = stream.ToArray();
        Assert.True(bomb.Length < ProductSheetColumns.MaxSizeInBytes);
        Assert.Equal("catalog.import.too_large", Reject(bomb).Code);
    }
}
