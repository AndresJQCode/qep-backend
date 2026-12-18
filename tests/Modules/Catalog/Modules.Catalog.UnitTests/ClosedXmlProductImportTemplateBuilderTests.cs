using ClosedXML.Excel;
using Modules.Catalog.Infrastructure.Excel;

namespace Modules.Catalog.UnitTests;

/// <summary>La plantilla de importación de productos (tarjeta 549): los mismos encabezados que escribe la exportación.</summary>
public sealed class ClosedXmlProductImportTemplateBuilderTests
{
    private static XLWorkbook Build(string[] currencies, string[] taxRates) =>
        new(new MemoryStream(new ClosedXmlProductImportTemplateBuilder().Build(currencies, taxRates)));

    [Fact]
    public void TheFirstSheetCarriesTheExportHeadersAndOneBasePricePerCurrency()
    {
        using var workbook = Build(["COP", "USD"], ["IVA 19%"]);

        var sheet = workbook.Worksheets.First();
        Assert.Equal("Productos", sheet.Name);
        Assert.Equal(
            [
                "Código", "Código de barras", "Producto", "Variante", "Descripción", "Estado", "Tasa de impuesto", "Maneja inventario",
                "Precio base COP", "Precio base USD",
            ],
            sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToArray());

        // Sólo los encabezados: la plantilla no trae filas de ejemplo que alguien pueda subir sin querer.
        Assert.True(sheet.Row(2).IsEmpty());
        Assert.True(sheet.Row(1).Style.Font.Bold);
    }

    [Fact]
    public void TheValuesSheetListsStatusesYesNoAndTaxRatesWithListValidation()
    {
        using var workbook = Build(["COP"], ["IVA 19%", "IVA 5%"]);

        var values = workbook.Worksheet("Valores válidos");
        Assert.Equal(["Estado", "Sí / No", "Tasas de impuesto"], values.Row(1).CellsUsed().Select(cell => cell.GetString()).ToArray());
        Assert.Equal(["Activo", "Inactivo"], ColumnValues(values, 1));
        Assert.Equal(["Sí", "No"], ColumnValues(values, 2));
        Assert.Equal(["IVA 19%", "IVA 5%"], ColumnValues(values, 3));

        // Estado (columna F), Tasa de impuesto (G) y Maneja inventario (H) llevan la lista desplegable de su columna de valores.
        var sheet = workbook.Worksheet("Productos");
        var lists = sheet.DataValidations
            .Where(validation => validation.AllowedValues == XLAllowedValues.List)
            .ToDictionary(
                validation => validation.Ranges.First().RangeAddress.FirstAddress.ColumnLetter,
                validation => validation.MinValue);

        Assert.Equal(["F", "G", "H"], lists.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("'Valores válidos'!$A$2:$A$3", lists["F"]);
        Assert.Equal("'Valores válidos'!$C$2:$C$3", lists["G"]);
        Assert.Equal("'Valores válidos'!$B$2:$B$3", lists["H"]);
    }

    [Fact]
    public void WithoutTaxRatesTheTaxColumnHasNoListInsteadOfAnEmptyOne()
    {
        using var workbook = Build(["COP"], []);

        var columns = workbook.Worksheet("Productos").DataValidations
            .Select(validation => validation.Ranges.First().RangeAddress.FirstAddress.ColumnLetter)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["F", "H"], columns);
    }

    private static string[] ColumnValues(IXLWorksheet sheet, int column) =>
        sheet.Column(column).CellsUsed().Skip(1).Select(cell => cell.GetString()).ToArray();
}
