using ClosedXML.Excel;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Excel;

namespace Modules.Wms.UnitTests;

/// <summary>La plantilla de la carga inicial explica cada columna y lista las ubicaciones que reciben saldo, sin tocar la hoja que
/// importa: «Saldos» sigue primera, con los seis encabezados en orden y sin filas.</summary>
public sealed class ClosedXmlInitialBalanceTemplateBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly InitialBalanceTemplateData TwoLocations = new(
    [
        new InitialBalanceTemplateLocation("BOG", "A-01", "BOG/A/A-01", null),
        new InitialBalanceTemplateLocation("BOG", "A-02", "BOG/A/A-02", "Blocked"),
    ]);

    private static XLWorkbook Open(InitialBalanceTemplateData data)
    {
        var bytes = new ClosedXmlInitialBalanceTemplateBuilder().Build(data);
        return new XLWorkbook(new MemoryStream(bytes));
    }

    [Fact]
    public void TheFirstSheetIsSaldosWithTheSixHeadersInOrderAndNoRows()
    {
        using var workbook = Open(TwoLocations);

        var sheet = workbook.Worksheets.First();
        Assert.Equal("Saldos", sheet.Name);
        Assert.Equal(
            ["code", "location", "lot", "expiration", "quantity", "uom"],
            sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToList());
        Assert.Equal(1, sheet.LastRowUsed()?.RowNumber());
    }

    [Fact]
    public void EveryHeaderCarriesANote()
    {
        using var workbook = Open(TwoLocations);

        var sheet = workbook.Worksheet("Saldos");
        for (var column = 1; column <= 6; column++)
        {
            var cell = sheet.Cell(1, column);
            Assert.True(cell.HasComment, $"El encabezado «{cell.GetString()}» no tiene nota.");
            Assert.False(string.IsNullOrWhiteSpace(cell.GetComment().Text));
        }
    }

    [Fact]
    public void TheWorkbookHasTheInstructionsAndTheLocationsSheets()
    {
        using var workbook = Open(TwoLocations);

        Assert.Equal(["Saldos", "Instrucciones", "Ubicaciones"], workbook.Worksheets.Select(sheet => sheet.Name).ToList());

        var instructions = workbook.Worksheet("Instrucciones");
        var columns = Enumerable.Range(1, 6).Select(index => instructions.Cell(1, index).GetString()).ToList();
        Assert.Equal(["Columna", "Qué va", "Obligatoria"], columns.Take(3));
        var described = instructions.Column(1).CellsUsed().Select(cell => cell.GetString()).ToList();
        foreach (var name in InitialBalanceColumns.Ordered)
        {
            Assert.Contains(name, described);
        }

        Assert.Contains(
            instructions.CellsUsed(), cell => cell.GetString().Contains("sólo se importa la hoja «Saldos»", StringComparison.Ordinal));
    }

    [Fact]
    public void TheLocationsSheetListsEachLocationWithItsMark()
    {
        using var workbook = Open(TwoLocations);

        var sheet = workbook.Worksheet("Ubicaciones");
        Assert.Equal(
            ["bodega", "ubicación", "ruta", "estado"], sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToList());
        Assert.Equal(["BOG", "A-01", "BOG/A/A-01", string.Empty], Enumerable.Range(1, 4).Select(index => sheet.Cell(2, index).GetString()).ToList());
        Assert.Equal(
            ["BOG", "A-02", "BOG/A/A-02", "Bloqueada: no recibe saldo"],
            Enumerable.Range(1, 4).Select(index => sheet.Cell(3, index).GetString()).ToList());
        Assert.Equal(3, sheet.LastRowUsed()?.RowNumber());
    }

    [Fact]
    public void ALocationInCountShowsItInSpanish()
    {
        using var workbook = Open(new InitialBalanceTemplateData([new InitialBalanceTemplateLocation("BOG", "C-01", "BOG/C/C-01", "Counting")]));

        Assert.Equal("En conteo: no recibe saldo", workbook.Worksheet("Ubicaciones").Cell(2, 4).GetString());
    }

    [Fact]
    public void TheInstructionsSayTheFileLoadsIntoTheChosenWarehouse()
    {
        using var workbook = Open(TwoLocations);

        Assert.Contains(
            workbook.Worksheet("Instrucciones").CellsUsed(),
            cell => cell.GetString().Contains("la bodega que eliges al subirlo", StringComparison.Ordinal));
    }

    [Fact]
    public void WithoutLocationsTheLocationsSheetOnlyHasHeaders()
    {
        using var workbook = Open(new InitialBalanceTemplateData([]));

        Assert.Equal(1, workbook.Worksheet("Ubicaciones").LastRowUsed()?.RowNumber());
    }

    [Fact]
    public void TheReaderStillSeesTheTemplateAsValidWithNoRows()
    {
        var bytes = new ClosedXmlInitialBalanceTemplateBuilder().Build(TwoLocations);

        var sheet = new ClosedXmlInitialBalanceSheetReader().Parse(new MemoryStream(bytes), Ct);

        Assert.True(sheet.HasExpectedColumns);
        Assert.Empty(sheet.Rows);
    }
}
