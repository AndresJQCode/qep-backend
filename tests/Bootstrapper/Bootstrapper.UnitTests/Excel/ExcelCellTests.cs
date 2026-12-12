using BuildingBlocks.Infrastructure.Excel;
using ClosedXML.Excel;

namespace Bootstrapper.UnitTests.Excel;

/// <summary>
/// La lectura de una celda como texto invariante que comparten los importadores de Excel (Hr, Payroll y ServiceContracts): una cédula con
/// formato de sólo ceros conserva los ceros a la izquierda, y el resto sale sin depender de la configuración regional de quien hizo el archivo.
/// </summary>
public sealed class ExcelCellTests
{
    [Fact]
    public void ADigitsOnlyFormatKeepsTheLeadingZeros()
    {
        var cell = NumberCell(12345, "0000000");

        Assert.Equal("0012345", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void ASixteenDigitNumberWithFormatZeroIsNotRounded()
    {
        var cell = NumberCell(1234567890123456, "0");

        Assert.Equal("1234567890123456", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void ADigitsOnlyFormatLongerThanTheCapReadsUnpadded()
    {
        // Un libro hostil puede declarar un formato de miles de ceros: rellenar a esa longitud amplificaría la memoria.
        var cell = NumberCell(12345, new string('0', 25));

        Assert.Equal("12345", ExcelCell.ReadText(cell));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("000")]
    public void ADecimalWithADigitsOnlyFormatIsNotRounded(string format)
    {
        var cell = NumberCell(19.99, format);

        Assert.Equal("19.99", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void ADateReadsAsIsoDate()
    {
        var cell = NewCell();
        cell.Value = new DateTime(2026, 3, 10);

        Assert.Equal("2026-03-10", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void AnyOtherNumberReadsInvariant()
    {
        var cell = NumberCell(1234.5, "#,##0.00");

        Assert.Equal("1234.5", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void TextIsTrimmed()
    {
        var cell = NewCell();
        cell.Value = "  abc ";

        Assert.Equal("abc", ExcelCell.ReadText(cell));
    }

    [Fact]
    public void ABlankCellIsNull()
    {
        var empty = NewCell();
        var spaces = NewCell();
        spaces.Value = "   ";

        Assert.Null(ExcelCell.ReadText(empty));
        Assert.Null(ExcelCell.ReadText(spaces));
    }

    private static IXLCell NumberCell(double value, string format)
    {
        var cell = NewCell();
        cell.Value = value;
        cell.Style.NumberFormat.Format = format;
        return cell;
    }

    // Un libro en memoria por celda: la hoja no se comparte, así que una prueba no ve el formato de otra.
    private static IXLCell NewCell() => new XLWorkbook().AddWorksheet("Hoja").Cell(1, 1);
}
