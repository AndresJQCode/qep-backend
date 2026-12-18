using ClosedXML.Excel;
using Modules.Catalog.Application;

namespace Modules.Catalog.Infrastructure.Excel;

/// <summary>
/// La plantilla de importación de productos con ClosedXML (tarjeta 549): la hoja <c>Productos</c> con los ocho encabezados fijos de la
/// exportación y un <c>Precio base {MONEDA}</c> por moneda, y la hoja <c>Valores válidos</c> con una columna por lista. Las columnas
/// <c>Estado</c>, <c>Tasa de impuesto</c> y <c>Maneja inventario</c> llevan la validación de lista, para que no se pueda teclear un valor
/// que la importación rechace. Sólo encabezados: sin filas de ejemplo que alguien pueda subir sin querer.
/// </summary>
internal sealed class ClosedXmlProductImportTemplateBuilder : IProductImportTemplateBuilder
{
    // `AdjustToContents()` ajusta al ancho exacto del texto, sin margen; mismo piso que la exportación y la plantilla de clientes.
    private const double MinimumColumnWidth = 14;

    // Filas con lista desplegable: el tope de filas de la importación (la 1 es el encabezado).
    private const int ValidationRows = ProductSheetColumns.MaxRows;

    public byte[] Build(IReadOnlyList<string> currencies, IReadOnlyList<string> taxRateNames)
    {
        using var workbook = new XLWorkbook();
        var data = workbook.Worksheets.Add(ProductSheetColumns.DataSheetName);

        var headers = new List<string>(ProductSheetColumns.FixedHeaders);
        headers.AddRange(currencies.Select(ProductSheetColumns.BasePrice));
        for (var column = 0; column < headers.Count; column++)
        {
            data.Cell(1, column + 1).Value = headers[column];
        }

        data.SheetView.FreezeRows(1);
        data.Row(1).Style.Font.Bold = true;

        // Código y código de barras como texto: un cero a la izquierda no se pierde al escribirlo.
        foreach (var header in new[] { ProductSheetColumns.Code, ProductSheetColumns.Barcode })
        {
            var column = ColumnOf(header);
            data.Range(2, column, ValidationRows + 1, column).Style.NumberFormat.Format = "@";
        }

        var dataColumns = data.Columns(1, headers.Count);
        dataColumns.AdjustToContents();
        ApplyMinimumWidth(dataColumns);

        var reference = workbook.Worksheets.Add(ProductSheetColumns.ValuesSheetName);
        AddList(data, reference, 1, ProductSheetColumns.StatusValuesTitle, [ProductSheetColumns.Active, ProductSheetColumns.Inactive], ProductSheetColumns.Status);
        AddList(data, reference, 2, ProductSheetColumns.YesNoValuesTitle, [ProductSheetColumns.Yes, ProductSheetColumns.No], ProductSheetColumns.TracksInventory);
        // Sin tasas de impuesto no hay lista que validar: una validación sobre un rango vacío sólo mostraría errores en Excel.
        AddList(data, reference, 3, ProductSheetColumns.TaxRateValuesTitle, taxRateNames, taxRateNames.Count > 0 ? ProductSheetColumns.TaxRate : null);

        reference.Row(1).Style.Font.Bold = true;
        var referenceColumns = reference.Columns(1, 3);
        referenceColumns.AdjustToContents();
        ApplyMinimumWidth(referenceColumns);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static int ColumnOf(string header) => ProductSheetColumns.FixedHeaders.ToList().IndexOf(header) + 1;

    // Una columna de «Valores válidos» y, si se pide, la validación de lista sobre la columna de «Productos» que la usa.
    private static void AddList(
        IXLWorksheet data, IXLWorksheet reference, int referenceColumn, string title, IReadOnlyList<string> values, string? header)
    {
        reference.Cell(1, referenceColumn).Value = title;
        for (var index = 0; index < values.Count; index++)
        {
            reference.Cell(index + 2, referenceColumn).Value = values[index];
        }

        if (header is null || values.Count == 0)
        {
            return;
        }

        var letter = reference.Cell(1, referenceColumn).Address.ColumnLetter;
        var column = ColumnOf(header);
        var validation = data.Range(2, column, ValidationRows + 1, column).CreateDataValidation();
        validation.List($"'{ProductSheetColumns.ValuesSheetName}'!${letter}$2:${letter}${values.Count + 1}", true);
        validation.IgnoreBlanks = true;
    }

    private static void ApplyMinimumWidth(IXLColumns columns)
    {
        foreach (var column in columns)
        {
            if (column.Width < MinimumColumnWidth)
            {
                column.Width = MinimumColumnWidth;
            }
        }
    }
}
