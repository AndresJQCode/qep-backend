using ClosedXML.Excel;
using Modules.Payroll.Application;
using Modules.Payroll.Infrastructure.Excel;

namespace Modules.Payroll.IntegrationTests;

/// <summary>The structural reader of the novelties file: it must not walk a file past the row limit (a hostile workbook can claim a million rows).</summary>
public sealed class ClosedXmlInputsImporterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemoryStream Workbook(int dataRows, int? strayRow = null)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(InputsImportColumns.DataSheetName);
        for (var column = 0; column < InputsImportColumns.Ordered.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = InputsImportColumns.Ordered[column];
        }

        for (var row = 0; row < dataRows; row++)
        {
            sheet.Cell(row + 2, 1).Value = "1001";
            sheet.Cell(row + 2, 3).Value = "Comisiones";
            sheet.Cell(row + 2, 5).Value = "1";
        }

        if (strayRow is { } stray)
        {
            sheet.Cell(stray, 1).Value = "1001";
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    // The template before the marks: the six columns, in its order. The two new ones are optional, every other one still is not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheMarkColumnsAreOptional(bool withMarks)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Novedades");
        string[] headers = ["NÚMERO DE DOCUMENTO", "EMPLEADO", "CONCEPTO", "HORAS", "VALOR", "CONSTITUTIVO DE SALARIO"];
        headers = withMarks ? [.. headers, "ocasional", "Ya pagado"] : headers;
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
        }

        sheet.Cell(2, 1).Value = "1001";
        sheet.Cell(2, 3).Value = "Comisiones";
        if (withMarks)
        {
            sheet.Cell(2, 7).Value = "Sí";
            sheet.Cell(2, 8).Value = "No";
        }

        await using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var row = Assert.Single(await new ClosedXmlInputsImporter().ReadAsync(stream, Ct));

        Assert.Equal("Comisiones", row.Cells[InputsImportColumns.Concept]);
        Assert.Equal(withMarks ? "Sí" : null, row.Cells.GetValueOrDefault(InputsImportColumns.Occasional));
        Assert.Equal(withMarks ? "No" : null, row.Cells.GetValueOrDefault(InputsImportColumns.AlreadyPaid));
    }

    [Fact]
    public async Task ItStopsOneRowPastTheLimit()
    {
        await using var stream = Workbook(InputsImportColumns.MaxRows + 50);

        var rows = await new ClosedXmlInputsImporter().ReadAsync(stream, Ct);

        // MaxRows + 1 is enough for the analyzer to answer too_many_rows; the rest is never read.
        Assert.Equal(InputsImportColumns.MaxRows + 1, rows.Count);
    }

    [Fact]
    public async Task AFileWithinTheLimitIsReadWhole()
    {
        await using var stream = Workbook(InputsImportColumns.MaxRows, strayRow: 700_000);

        var rows = await new ClosedXmlInputsImporter().ReadAsync(stream, Ct);

        Assert.Equal(InputsImportColumns.MaxRows + 1, rows.Count);
        Assert.Equal(700_000, rows[^1].RowNumber);
    }
}
