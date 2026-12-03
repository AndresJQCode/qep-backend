using ClosedXML.Excel;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Excel;

/// <summary>Arma la plantilla de la carga inicial con ClosedXML. La primera hoja, «Saldos», es la única que lee
/// <see cref="ClosedXmlInitialBalanceSheetReader"/>: los seis encabezados en el orden de <see cref="InitialBalanceColumns.Ordered"/>, una
/// nota cada uno y ninguna fila. «Instrucciones» y «Ubicaciones» son sólo ayuda para quien llena el archivo.</summary>
internal sealed class ClosedXmlInitialBalanceTemplateBuilder : IInitialBalanceTemplateBuilder
{
    // Cada frase sale de InitialBalanceRowRules y de PreviewInitialBalancesHandler: si una regla cambia, cambia acá.
    private static readonly (string Column, string What, bool Required)[] Guide =
    [
        (InitialBalanceColumns.Code,
            "Código de la variante del producto, escrito igual que en el catálogo (distingue mayúsculas de minúsculas). No se busca por código de barras.",
            true),
        (InitialBalanceColumns.Location,
            "Código de la ubicación de la bodega donde está el producto. Las válidas están en la hoja «Ubicaciones».",
            true),
        (InitialBalanceColumns.Lot,
            "Lote. Obligatorio si el producto maneja lotes y no se admite si no los maneja. Los productos con serie no se pueden cargar por esta hoja.",
            false),
        (InitialBalanceColumns.Expiration,
            "Vencimiento del lote nuevo, en AAAA-MM-DD o DD/MM/AAAA. Sólo aplica si el producto maneja vencimiento; un lote que ya existe conserva su fecha y, si escribes otra distinta, la fila se rechaza.",
            false),
        (InitialBalanceColumns.Quantity,
            "Cantidad mayor que cero, en la unidad de la columna uom. Admite decimales (con punto o con coma) hasta la precisión de la unidad base; no admite negativos ni separador de miles.",
            true),
        (InitialBalanceColumns.Uom,
            "Unidad de medida: la unidad base de la variante o una de sus presentaciones. Si va vacía, la cantidad se toma en la unidad base.",
            false),
    ];

    public byte[] Build(InitialBalanceTemplateData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        using var workbook = new XLWorkbook();
        BuildBalances(workbook.Worksheets.Add("Saldos"));
        BuildInstructions(workbook.Worksheets.Add("Instrucciones"));
        BuildLocations(workbook.Worksheets.Add("Ubicaciones"), data);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void BuildBalances(IXLWorksheet sheet)
    {
        for (var column = 0; column < InitialBalanceColumns.Ordered.Count; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = InitialBalanceColumns.Ordered[column];
            cell.Style.Font.Bold = true;
            var note = cell.CreateComment();
            note.AddText(Guide.First(item => item.Column == InitialBalanceColumns.Ordered[column]).What);
        }

        sheet.Columns().AdjustToContents();
    }

    private static void BuildInstructions(IXLWorksheet sheet)
    {
        string[] headers = ["Columna", "Qué va", "Obligatoria"];
        for (var column = 0; column < headers.Length; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
        }

        for (var index = 0; index < Guide.Length; index++)
        {
            sheet.Cell(index + 2, 1).Value = Guide[index].Column;
            sheet.Cell(index + 2, 2).Value = Guide[index].What;
            sheet.Cell(index + 2, 3).Value = Guide[index].Required ? "Sí" : "No";
        }

        sheet.Cell(Guide.Length + 3, 1).Value =
            "Ojo: sólo se importa la hoja «Saldos». Las hojas «Instrucciones» y «Ubicaciones» son de consulta y no se leen.";
        sheet.Cell(Guide.Length + 4, 1).Value =
            "El archivo se carga en la bodega que eliges al subirlo: usa sólo ubicaciones de esa bodega (la columna bodega de «Ubicaciones» es de consulta). Las ubicaciones bloqueadas o en conteo no reciben saldo.";
        sheet.Column(1).AdjustToContents();
        sheet.Column(2).Width = 90;
        sheet.Column(2).Style.Alignment.WrapText = true;
        sheet.Column(3).AdjustToContents();
    }

    private static void BuildLocations(IXLWorksheet sheet, InitialBalanceTemplateData data)
    {
        string[] headers = ["bodega", "ubicación", "ruta", "estado"];
        for (var column = 0; column < headers.Length; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
        }

        for (var index = 0; index < data.Locations.Count; index++)
        {
            var location = data.Locations[index];
            sheet.Cell(index + 2, 1).Value = location.WarehouseCode;
            sheet.Cell(index + 2, 2).Value = location.Code;
            sheet.Cell(index + 2, 3).Value = location.Path;
            if (location.Status is not null)
            {
                sheet.Cell(index + 2, 4).Value = StatusText(location.Status);
            }
        }

        sheet.Columns().AdjustToContents();
    }

    // El Excel le llega a una persona y nadie lo traduce después (a diferencia del JSON, que traduce el frontend): el estado
    // va en español y dice por qué la fila se rechazaría (LocationBlocked / LocationCounting en InitialBalanceRowRules).
    private static string StatusText(string status) => status switch
    {
        "Blocked" => "Bloqueada: no recibe saldo",
        "Counting" => "En conteo: no recibe saldo",
        _ => status,
    };
}
