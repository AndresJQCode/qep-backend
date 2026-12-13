using ClosedXML.Excel;
using Modules.ServiceContracts.Application;
using Modules.ServiceContracts.Infrastructure.Excel;

namespace Modules.ServiceContracts.IntegrationTests;

/// <summary>El lector estructural del Excel de cobros: una cédula con ceros a la izquierda llega con sus ceros (no necesita contenedor).</summary>
public sealed class ClosedXmlServiceContractsImporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APriceWithDecimalsAndAZeroFormatIsNotRounded()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Cobros");
        for (var column = 0; column < ServiceContractsImportColumns.Ordered.Count; column++)
        {
            var name = ServiceContractsImportColumns.Ordered[column];
            sheet.Cell(1, column + 1).Value = name;
            sheet.Cell(2, column + 1).Value = "dato";
            if (name == ServiceContractsImportColumns.Price)
            {
                // Una celda mostrada sin decimales (formato 0) sigue guardando 19,99: el precio importado es el guardado, no el mostrado.
                sheet.Cell(2, column + 1).Value = 19.99;
                sheet.Cell(2, column + 1).Style.NumberFormat.Format = "0";
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var rows = await new ClosedXmlServiceContractsImporter().ReadAsync(stream, Ct);

        var row = Assert.Single(rows);
        Assert.Equal("19.99", row.Price);
    }

    [Fact]
    public async Task ADocumentNumberWithLeadingZerosKeepsThem()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Cobros");
        for (var column = 0; column < ServiceContractsImportColumns.Ordered.Count; column++)
        {
            var name = ServiceContractsImportColumns.Ordered[column];
            sheet.Cell(1, column + 1).Value = name;
            sheet.Cell(2, column + 1).Value = "dato";
            if (name == ServiceContractsImportColumns.IdentificationNumber)
            {
                // Excel guarda 0012345 como el número 12345 con formato 0000000: lo que la persona ve son siete dígitos.
                sheet.Cell(2, column + 1).Value = 12345;
                sheet.Cell(2, column + 1).Style.NumberFormat.Format = "0000000";
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var rows = await new ClosedXmlServiceContractsImporter().ReadAsync(stream, Ct);

        var row = Assert.Single(rows);
        Assert.Equal("0012345", row.IdentificationNumber);
    }
}
