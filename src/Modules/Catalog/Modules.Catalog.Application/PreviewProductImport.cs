using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

/// <summary>El Excel subido a <c>POST /catalog/products/import/preview</c>. El stream del <c>IFormFile</c> vive en <c>File.Content</c> (<see cref="ProductImportFile"/>) mientras dura el request.</summary>
public sealed record PreviewProductImportCommand(Guid TenantId, ProductImportFile File)
    : ICommand<ProductImportPreviewDto>;

/// <summary>
/// La vista previa: el mismo análisis que la confirmación, sin escribir nada (el plan se calcula sobre los agregados sin tocarlos y
/// nadie llama a <c>SaveChangesAsync</c>). El permiso se revalida antes de leer el archivo.
/// </summary>
public sealed class PreviewProductImportHandler(
    IExecutionContext executionContext,
    ProductImportAnalyzer analyzer)
    : ICommandHandler<PreviewProductImportCommand, ProductImportPreviewDto>
{
    public async Task<ProductImportPreviewDto> HandleAsync(
        PreviewProductImportCommand command, CancellationToken cancellationToken)
    {
        CatalogAuthorization.EnsureAuthorized(executionContext, command.TenantId, CatalogPermissions.ProductManage);

        var analysis = await analyzer.AnalyzeAsync(
            command.TenantId, command.File, cancellationToken);

        return new ProductImportPreviewDto(
            analysis.FileName,
            analysis.TotalRows,
            analysis.ValidRows
                .Select(row => new ProductImportRowPreviewDto(
                    row.RowNumber, new ProductImportRowProductDto(row.Name, row.Code, row.Action), row.VariantName))
                .ToList(),
            analysis.Errors,
            analysis.Warnings,
            new ProductImportSummaryDto(
                ProductsToCreate: analysis.Plan.Creates.Count,
                ProductsToUpdate: analysis.Plan.Updates.Count,
                Variants: analysis.ValidRows.Count));
    }
}
