using BuildingBlocks.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

/// <summary>El Excel subido a <c>POST /catalog/products/import</c>.</summary>
public sealed record ImportProductsCommand(Guid TenantId, string FileName, long SizeInBytes, Stream Content)
    : ICommand<ProductImportResultDto>;

/// <summary>
/// La confirmación, todo o nada (tarjeta 549): vuelve a analizar el archivo entero y, con alguna fila con <b>error</b>, responde 422
/// <c>catalog.import.rows_invalid</c> sin escribir: el plan vive sólo en memoria y nadie llamó a <c>SaveChangesAsync</c>. Los avisos no
/// bloquean. Sin errores aplica el plan sobre los agregados con seguimiento y guarda **una sola vez**: productos, variantes, precios,
/// escalas, historial de precios y auditoría (que viaja por el outbox, en el mismo <c>DbContext</c>) entran juntos o no entra nada. No hace
/// falta <c>BeginTransactionAsync</c>: sólo se usa con dos guardados o una consulta que debe quedar adentro, y acá no hay ninguno.
/// Las carreras entre el análisis y el guardado las cierra <c>CatalogUnitOfWork</c> sin código nuevo: el token de versión es 412
/// <c>concurrency.conflict</c> y los índices únicos de código y de código de barras, 422 <c>catalog.product.code_taken</c> /
/// <c>catalog.variant.barcode_taken</c>.
/// </summary>
public sealed class ImportProductsHandler(
    IExecutionContext executionContext,
    ProductImportAnalyzer analyzer,
    IProductRepository repository,
    ICatalogUnitOfWork unitOfWork,
    ICatalogAuditPublisher auditPublisher)
    : ICommandHandler<ImportProductsCommand, ProductImportResultDto>
{
    // audit.entries.resource_id es varchar(150) y la proyección de auditoría es compartida por todos los tenants: un nombre de archivo
    // más largo hace fallar el INSERT (22001) y detiene la proyección de todos. 120 deja margen bajo el límite.
    private const int MaxAuditResourceIdLength = 120;

    public async Task<ProductImportResultDto> HandleAsync(ImportProductsCommand command, CancellationToken cancellationToken)
    {
        // Antes de leer el archivo: quien no puede escribir en el catálogo de este tenant no llega a verlo analizado.
        CatalogAuthorization.EnsureAuthorized(executionContext, command.TenantId, CatalogPermissions.ProductManage);

        var analysis = await analyzer.AnalyzeAsync(
            command.TenantId, command.FileName, command.SizeInBytes, command.Content, cancellationToken);
        if (analysis.Errors.Count > 0)
        {
            throw new CatalogDomainException(
                ProductImportErrorCodes.RowsInvalid, "El archivo tiene filas con errores. Corrígelas y vuelve a intentar.");
        }

        var now = analysis.OccurredAt;
        foreach (var create in analysis.Plan.Creates)
        {
            ApplyCreate(command.TenantId, create, now);
        }

        foreach (var update in analysis.Plan.Updates.Where(update => update.IsChanged))
        {
            ApplyUpdate(command.TenantId, update, now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "catalog.product.imported",
            analysis.FileName.Length > MaxAuditResourceIdLength ? analysis.FileName[..MaxAuditResourceIdLength] : analysis.FileName,
            $"success:{analysis.TotalRows}",
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Todo o nada: un 200 siempre dice que entró todo. Los errores de fila no llegan acá, son el 422 de arriba.
        return new ProductImportResultDto(
            analysis.FileName, now, analysis.TotalRows, ImportedCount: analysis.TotalRows, ErrorCount: 0, Errors: []);
    }

    private void ApplyCreate(Guid tenantId, PlannedProductCreate create, DateTimeOffset now)
    {
        var product = create.Product;
        repository.Add(product);
        PublishProduct(tenantId, "catalog.product.created", product, now);

        // Un producto nace activo: el «Inactivo» de la fila lo desactiva justo después.
        if (create.StartsInactive)
        {
            product.Deactivate(now);
            PublishProduct(tenantId, "catalog.product.deactivated", product, now);
        }
    }

    private void ApplyUpdate(Guid tenantId, PlannedProductUpdate update, DateTimeOffset now)
    {
        var product = update.Product;
        var wasActive = product.IsActive;

        // Antes de Update: la comparación necesita el precio de antes, y después de aplicarlo ya no existe en ningún lado. Las filas
        // entran al seguimiento y viajan en el mismo guardado que el producto.
        repository.AddPriceChanges(ProductPriceChangeDetector.Detect(product, update.Variants, executionContext.SubjectId, now));

        // Update exige un producto activo: uno inactivo se activa, se actualiza y vuelve a quedar como dice el archivo, en el mismo guardado.
        if (!wasActive)
        {
            product.Activate(now);
        }

        // Lo que la importación no dice se conserva tal cual: categoría, tipo, unidad de venta, galería y visibilidad en la tienda.
        product.Update(
            update.Name,
            new ProductDetails
            {
                Description = update.Description,
                TaxRateId = update.TaxRateId,
                CategoryId = product.CategoryId,
                Kind = product.Kind,
                SalesUnit = product.SalesUnit,
            },
            product.OptionIds.ToArray(),
            update.Variants,
            product.Gallery.Select(image => image.FileId).ToArray(),
            now,
            deletedVariantIds: null,
            visibleInStore: null,
            tracksInventory: update.TracksInventory);

        if (!update.IsActiveAfter)
        {
            product.Deactivate(now);
        }

        PublishProduct(tenantId, "catalog.product.updated", product, now);
        if (wasActive != update.IsActiveAfter)
        {
            PublishProduct(
                tenantId, update.IsActiveAfter ? "catalog.product.activated" : "catalog.product.deactivated", product, now);
        }
    }

    private void PublishProduct(Guid tenantId, string action, Product product, DateTimeOffset now) =>
        auditPublisher.Publish(tenantId, executionContext.SubjectId, action, product.Id.ToString(), "success", now);
}
