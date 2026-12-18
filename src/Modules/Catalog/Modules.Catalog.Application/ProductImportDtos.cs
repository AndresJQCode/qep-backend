namespace Modules.Catalog.Application;

// Los contratos de la importación de productos desde Excel (tarjeta 549). El consumidor es la pantalla de importación de qep-frontend y
// ninguno más: cada forma se decide por lo que la pantalla necesita dibujar, y el motivo va en el DTO.

/// <summary>Las dos acciones que la vista previa le dice a la pantalla que hará con una fila.</summary>
public static class ProductImportActions
{
    public const string Create = "create";

    public const string Update = "update";
}

/// <summary>
/// Un error o un aviso de una fila: mismo shape que <c>ImportRowErrorDto</c> de Contratos de servicio, para que la pantalla de importación
/// pinte los dos con el mismo componente. <c>Message</c> viene en español y es lo que muestra el frontend si no conoce el <c>Code</c>;
/// <c>Field</c> es la propiedad de la fila que la pantalla marca (<c>Code</c>, <c>Name</c>, <c>Prices.COP</c>, <c>Discounts.1-9</c>…) o
/// <c>null</c> cuando el error es de la fila entera.
/// </summary>
public sealed record ProductImportRowIssueDto(int RowNumber, string Code, string Message, string? Field);

/// <param name="Action"><c>create</c> o <c>update</c>. Una fila de un producto que no cambia nada también es <c>update</c>: el contrato
/// sólo conoce esas dos.</param>
public sealed record ProductImportRowProductDto(string Name, string Code, string Action);

/// <param name="RowNumber">La fila del Excel: la 1 es el encabezado, así que los datos empiezan en la 2.</param>
/// <param name="VariantName">El texto de «Variante» de la fila, recortado; <c>null</c> si viene vacío o la columna no está. Informativo:
/// la importación no crea variantes a partir de él.</param>
public sealed record ProductImportRowPreviewDto(int RowNumber, ProductImportRowProductDto Product, string? VariantName);

/// <param name="ProductsToCreate">Filas válidas de alta.</param>
/// <param name="ProductsToUpdate">Productos guardados distintos con alguna fila válida: un producto con tres variantes en el archivo cuenta
/// uno, no tres. Es lo que la pantalla muestra como «productos a actualizar».</param>
/// <param name="Variants">Filas válidas: una por variante.</param>
public sealed record ProductImportSummaryDto(int ProductsToCreate, int ProductsToUpdate, int Variants);

/// <summary>
/// La vista previa: lo que haría la confirmación con este mismo archivo, sin escribir nada. Los <c>Errors</c> bloquean la importación y los
/// <c>Warnings</c> no. Una fila con error no está en <c>ValidRows</c> ni cuenta en <c>Summary</c>.
/// </summary>
public sealed record ProductImportPreviewDto(
    string FileName,
    int TotalRows,
    IReadOnlyList<ProductImportRowPreviewDto> ValidRows,
    IReadOnlyList<ProductImportRowIssueDto> Errors,
    IReadOnlyList<ProductImportRowIssueDto> Warnings,
    ProductImportSummaryDto Summary);

/// <summary>
/// El resultado de la confirmación. Como la importación es todo o nada, un <c>200</c> siempre trae <c>ImportedCount</c> igual a
/// <c>TotalRows</c>, <c>ErrorCount</c> en 0 y <c>Errors</c> vacío: una fila con error es <c>422 catalog.import.rows_invalid</c> y no
/// escribe nada. La forma se conserva para que la pantalla lea el mismo contrato de las demás importaciones (<c>ErrorCount</c> y
/// <c>Errors</c> existen para ese lector), y porque una importación parcial, si algún día existe, no cambia el contrato.
/// </summary>
public sealed record ProductImportResultDto(
    string FileName,
    DateTimeOffset ReceivedAt,
    int TotalRows,
    int ImportedCount,
    int ErrorCount,
    IReadOnlyList<ProductImportRowIssueDto> Errors);

public sealed record ProductImportTemplateFile(byte[] Content, string FileName);
