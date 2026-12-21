using BuildingBlocks.Infrastructure.Excel;
using ClosedXML.Excel;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Infrastructure.Excel;

/// <summary>
/// Lee el Excel de productos con ClosedXML (tarjeta 549). Sólo parseo estructural: ubica las columnas por su encabezado, recortado y sin
/// distinguir mayúsculas (una persona que reordena columnas es más probable que una que reordena texto), y devuelve el texto crudo de
/// cada celda. Ninguna regla de negocio vive acá; eso es <c>ExcelProductRowRules</c> y <c>ProductImportAnalyzer</c>, en Application.
/// </summary>
internal sealed class ClosedXmlProductImporter : IExcelProductImporter
{
    public ExcelProductSheet Read(Stream content, int maxRows, CancellationToken cancellationToken)
    {
        // Antes de ClosedXML: el rechazo por tamaño es su propio 422, no un «archivo ilegible».
        using var buffered = BufferWithinLimits(content, cancellationToken);

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(buffered);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Un archivo corrupto, protegido con contraseña o que no es un .xlsx (un .csv renombrado) revienta ClosedXML con excepciones de
            // bajo nivel que no le dicen nada a quien lo subió: el archivo no se puede leer, y eso es todo lo que hay que decir.
            throw Unreadable("No pudimos leer el archivo como un libro de Excel.");
        }

        using (workbook)
        {
            var sheet = workbook.Worksheets.FirstOrDefault() ?? throw Unreadable("El libro de Excel no tiene hojas.");
            return ReadSheet(sheet, maxRows, cancellationToken);
        }
    }

    // La guardia es la compartida con Clientes y WMS: acá sólo se traduce su veredicto a los códigos de Catálogo. El Length del multipart
    // lo declara el cliente, así que se mide lo que de verdad llega.
    private static MemoryStream BufferWithinLimits(Stream content, CancellationToken cancellationToken)
    {
        var buffered = SpreadsheetUploadGuard.Buffer(content, ProductSheetColumns.MaxSizeInBytes, cancellationToken);
        if (buffered.Verdict != SpreadsheetUploadVerdict.Ok)
        {
            throw TooLarge($"El archivo pasa de {ProductSheetColumns.MaxSizeInBytes / (1024 * 1024)} MB.");
        }

        var file = buffered.Content!;
        switch (SpreadsheetUploadGuard.EnsureWithinUncompressedLimit(file, SpreadsheetUploadGuard.ImportMaxUncompressedBytes, SpreadsheetUploadGuard.ImportMaxEntries, cancellationToken))
        {
            case SpreadsheetUploadVerdict.Ok:
                return file;
            case SpreadsheetUploadVerdict.TooLargeUncompressed:
                file.Dispose();
                throw TooLarge("El archivo es demasiado grande una vez descomprimido.");
            default:
                // No es un zip legible, o trae más entradas que un .xlsx: lo mismo que un archivo que ClosedXML no puede abrir.
                file.Dispose();
                throw Unreadable("No pudimos leer el archivo como un libro de Excel.");
        }
    }

    private static ExcelProductSheet ReadSheet(IXLWorksheet worksheet, int maxRows, CancellationToken cancellationToken)
    {
        var columns = MapHeaders(worksheet);

        var rows = new List<ExcelProductRow>();
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;

        // Una celda suelta muy abajo costaría recorrer hasta un millón de filas: se rechaza el archivo entero con el código que ya existe.
        if (SpreadsheetUploadGuard.SpansTooManyRows(lastRow, maxRows))
        {
            throw new CatalogDomainException(
                ProductImportErrorCodes.TooManyRows,
                $"La hoja llega hasta la fila {lastRow}: borra las filas sobrantes del final (se admiten hasta {maxRows} filas con datos).");
        }

        for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var row = worksheet.Row(rowNumber);
            var prices = columns.Prices.ToDictionary(entry => entry.Key, entry => ExcelCell.ReadText(row.Cell(entry.Value)), StringComparer.Ordinal);
            var discounts = columns.Discounts.ToDictionary(entry => entry.Key, entry => ExcelCell.ReadText(row.Cell(entry.Value)));
            var parsed = new ExcelProductRow(
                rowNumber,
                TextOf(row, columns, ProductSheetColumns.Code),
                TextOf(row, columns, ProductSheetColumns.Barcode),
                TextOf(row, columns, ProductSheetColumns.ProductName),
                TextOf(row, columns, ProductSheetColumns.VariantName),
                TextOf(row, columns, ProductSheetColumns.Description),
                TextOf(row, columns, ProductSheetColumns.Status),
                TextOf(row, columns, ProductSheetColumns.TaxRate),
                TextOf(row, columns, ProductSheetColumns.TracksInventory),
                prices,
                discounts);

            // Una fila en blanco entre los datos es ruido de formato, no una fila que reportar.
            if (IsBlank(parsed))
            {
                continue;
            }

            rows.Add(parsed);

            // Una fila más que el tope basta para que el análisis responda too_many_rows: no se sigue una hoja enorme para contarla.
            if (rows.Count > maxRows)
            {
                break;
            }
        }

        return new ExcelProductSheet(
            columns.Fixed.ContainsKey(ProductSheetColumns.Barcode),
            columns.Fixed.ContainsKey(ProductSheetColumns.VariantName),
            columns.Fixed.ContainsKey(ProductSheetColumns.Description),
            columns.Fixed.ContainsKey(ProductSheetColumns.Status),
            columns.Fixed.ContainsKey(ProductSheetColumns.TaxRate),
            columns.Fixed.ContainsKey(ProductSheetColumns.TracksInventory),
            [.. columns.Prices.Keys],
            [.. columns.Discounts.Keys],
            rows);
    }

    private static string? TextOf(IXLRow row, HeaderColumns columns, string header) =>
        columns.Fixed.TryGetValue(header, out var column) ? ExcelCell.ReadText(row.Cell(column)) : null;

    private static bool IsBlank(ExcelProductRow row) =>
        row.Code is null && row.Barcode is null && row.Name is null && row.Variant is null && row.Description is null
        && row.Status is null && row.TaxRate is null && row.TracksInventory is null
        && row.Prices.Values.All(value => value is null) && row.Discounts.Values.All(value => value is null);

    /// <summary>Dónde está cada columna reconocida, por número de columna de ClosedXML.</summary>
    private sealed record HeaderColumns(
        Dictionary<string, int> Fixed,
        Dictionary<string, int> Prices,
        Dictionary<ProductDiscountRange, int> Discounts);

    // Un encabezado reconocido y repetido es header_mismatch: dos «Precio base COP» con valores distintos no tienen un ganador honesto.
    // Cualquier otro encabezado (las columnas «Final …» derivadas, una de notas) se ignora.
    private static HeaderColumns MapHeaders(IXLWorksheet worksheet)
    {
        var fixedColumns = new Dictionary<string, int>(StringComparer.Ordinal);
        var prices = new Dictionary<string, int>(StringComparer.Ordinal);
        var discounts = new Dictionary<ProductDiscountRange, int>();

        var header = worksheet.Row(1);
        var lastColumn = header.LastCellUsed()?.Address.ColumnNumber ?? 0;
        for (var column = 1; column <= lastColumn; column++)
        {
            var text = header.Cell(column).GetString().Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (ProductSheetColumns.FixedHeaders.FirstOrDefault(
                    fixedHeader => string.Equals(fixedHeader, text, StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                RequireNew(fixedColumns.TryAdd(name, column), text);
            }
            else if (ProductSheetColumns.TryParseBasePrice(text, out var currency))
            {
                if (!Currencies.IsSupported(currency))
                {
                    throw HeaderMismatch($"La moneda de «{text}» no está en el catálogo de monedas.");
                }

                RequireNew(prices.TryAdd(currency, column), text);
            }
            else if (ProductSheetColumns.TryParseDiscount(text, out var fromUnit, out var toUnit))
            {
                RequireNew(discounts.TryAdd(new ProductDiscountRange(fromUnit, toUnit), column), text);
            }
            else if (ProductSheetColumns.IsDiscountHeader(text))
            {
                throw HeaderMismatch($"El encabezado «{text}» no es un rango de descuento válido: usa «Descuento 1-9 (%)».");
            }
        }

        if (!fixedColumns.ContainsKey(ProductSheetColumns.Code) || !fixedColumns.ContainsKey(ProductSheetColumns.ProductName))
        {
            throw HeaderMismatch(
                $"Faltan las columnas «{ProductSheetColumns.Code}» o «{ProductSheetColumns.ProductName}». Descarga la plantilla de nuevo.");
        }

        if (prices.Count == 0)
        {
            throw HeaderMismatch("Falta al menos una columna «Precio base» con su moneda, por ejemplo «Precio base COP».");
        }

        return new HeaderColumns(fixedColumns, prices, discounts);
    }

    private static void RequireNew(bool isNew, string header)
    {
        if (!isNew)
        {
            throw HeaderMismatch($"El encabezado «{header}» está repetido.");
        }
    }

    private static CatalogDomainException Unreadable(string message) => new(ProductImportErrorCodes.Unreadable, message);

    private static CatalogDomainException TooLarge(string message) => new(ProductImportErrorCodes.TooLarge, message);

    private static CatalogDomainException HeaderMismatch(string message) => new(ProductImportErrorCodes.HeaderMismatch, message);
}
