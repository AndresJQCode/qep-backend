using ClosedXML.Excel;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// El archivo de la importación de productos que arman las pruebas de integración: un libro de Excel con ClosedXML y el multipart que lo
/// sube. Un solo lugar, como <see cref="ProductBodies"/>: las clases de la importación (API, atomicidad, carrera) comparten el armado en
/// vez de copiarlo.
/// </summary>
internal static class ProductImportFiles
{
    public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Un libro con la primera hoja armada a mano: la primera fila son los encabezados.</summary>
    public static byte[] Workbook(string[] headers, params string?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Productos");
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
        }

        for (var row = 0; row < rows.Length; row++)
        {
            for (var column = 0; column < rows[row].Length; column++)
            {
                if (rows[row][column] is { } text)
                {
                    sheet.Cell(row + 2, column + 1).Value = text;
                }
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static MultipartFormDataContent Upload(byte[] content, string fileName = "productos.xlsx")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new(ExcelContentType);
        form.Add(file, "file", fileName);
        return form;
    }
}
