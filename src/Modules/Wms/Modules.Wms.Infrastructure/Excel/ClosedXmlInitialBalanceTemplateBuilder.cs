using ClosedXML.Excel;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Excel;

/// <summary>Arma la plantilla de la carga inicial con ClosedXML: una hoja con los seis encabezados que lee
/// <see cref="ClosedXmlInitialBalanceSheetReader"/>, en el orden de <see cref="InitialBalanceColumns.Ordered"/>, y ninguna fila.</summary>
internal sealed class ClosedXmlInitialBalanceTemplateBuilder : IInitialBalanceTemplateBuilder
{
    public byte[] Build()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Saldos");
        for (var column = 0; column < InitialBalanceColumns.Ordered.Count; column++)
        {
            var cell = sheet.Cell(1, column + 1);
            cell.Value = InitialBalanceColumns.Ordered[column];
            cell.Style.Font.Bold = true;
        }

        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
