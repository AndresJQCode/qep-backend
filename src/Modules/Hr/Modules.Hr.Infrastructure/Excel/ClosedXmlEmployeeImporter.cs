using BuildingBlocks.Infrastructure.Excel;
using ClosedXML.Excel;
using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.Infrastructure.Excel;

/// <summary>
/// Lee el Excel de empleados con ClosedXML (calco de <c>ClosedXmlServiceContractsImporter</c>). Sólo parseo estructural: lee la
/// primera hoja y ubica las 36 columnas por su encabezado, no por posición, y devuelve el texto crudo de cada celda. Las reglas
/// viven en Application.
/// </summary>
internal sealed class ClosedXmlEmployeeImporter : IExcelEmployeeImporter
{
    public Task<IReadOnlyList<ExcelEmployeeRow>> ReadAsync(Stream content, CancellationToken cancellationToken)
    {
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(content);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Un archivo corrupto, protegido o que no es un .xlsx revienta ClosedXML con excepciones de bajo nivel que no le dicen
            // nada a quien lo subió: el archivo no se puede leer, y eso es todo lo que hay que decir.
            throw new HrDomainException(HrErrorCodes.ImportUnreadable, "No pudimos leer el archivo como un libro de Excel.");
        }

        using (workbook)
        {
            var sheet = workbook.Worksheets.FirstOrDefault()
                ?? throw new HrDomainException(HrErrorCodes.ImportUnreadable, "El libro de Excel no tiene hojas.");
            return Task.FromResult<IReadOnlyList<ExcelEmployeeRow>>(Read(sheet, cancellationToken));
        }
    }

    private static List<ExcelEmployeeRow> Read(IXLWorksheet worksheet, CancellationToken cancellationToken)
    {
        var columnByName = MapHeaderColumns(worksheet);
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var expected in HrImportColumns.Ordered)
        {
            if (!columnByName.TryGetValue(HrText.Fold(expected)!, out var index))
            {
                throw new HrDomainException(
                    HrErrorCodes.ImportHeaderMismatch,
                    "Las columnas no coinciden con la plantilla. Descarga la plantilla de nuevo.");
            }

            indexes[expected] = index;
        }

        var rows = new List<ExcelEmployeeRow>();
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
        for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = worksheet.Row(rowNumber);
            var cells = HrImportColumns.Ordered.ToDictionary(column => column, column => ExcelCell.ReadText(row.Cell(indexes[column])), StringComparer.Ordinal);

            // Una fila en blanco entre los datos es ruido de formato, no una fila que reportar.
            if (cells.Values.All(cell => cell is null))
            {
                continue;
            }

            rows.Add(new ExcelEmployeeRow(rowNumber, cells));
        }

        return rows;
    }

    // Sin mayúsculas ni tildes: «Telefono» retipeado a mano es «Teléfono».
    private static Dictionary<string, int> MapHeaderColumns(IXLWorksheet worksheet)
    {
        var header = worksheet.Row(1);
        var lastColumn = header.LastCellUsed()?.Address.ColumnNumber ?? 0;
        var columnByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var column = 1; column <= lastColumn; column++)
        {
            if (HrText.Fold(header.Cell(column).GetString()) is { } name)
            {
                columnByName.TryAdd(name, column);
            }
        }

        return columnByName;
    }
}
