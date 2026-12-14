using BuildingBlocks.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;

namespace Modules.Catalog.Application;

/// <param name="ExpectedVersion">De <c>If-Match</c>; sin él el endpoint responde 428.</param>
public sealed record DeleteProductCommand(Guid TenantId, Guid ProductId, long ExpectedVersion)
    : ICommand<ProductDeletedResult>;

// El endpoint responde 204 y no lo mira; misma forma que CategoryDeletedResult.
public sealed record ProductDeletedResult(bool Deleted);

/// <summary>
/// Borra el producto para siempre, aunque lo usen cotizaciones, pedidos o POS (spec 2026-11-08, D-5): las líneas de
/// cotizaciones, pedidos y la caja se quedan con su código y su nombre congelados, los borradores y las solicitudes nuevas
/// de la tienda pierden la línea, y las fotos de la galería se liberan para que Storage las purgue. Todo en **una**
/// transacción: si un paso falla, no queda nada escrito, outbox incluido.
///
/// **El uso en WMS sí lo bloquea** (spec 2026-12-11): si alguna variante, activa o no, tiene uso en WMS (la lista de
/// <see cref="IVariantWmsUsageChecker"/>), responde 409 <c>catalog.product.in_use</c> y no borra nada; el ledger de WMS es
/// inmutable y no puede quedar apuntando a una variante inexistente. La salida es desactivar el producto. La consulta corre
/// después de la versión (412) y dentro de la transacción, antes de la limpieza.
/// </summary>
public sealed class DeleteProductHandler(
    IProductRepository repository,
    IProductDeletionCleanup cleanup,
    IVariantWmsUsageChecker wmsUsage,
    IProductImageReleasePublisher imageReleasePublisher,
    ICatalogUnitOfWork unitOfWork,
    ICatalogAuditPublisher auditPublisher,
    IExecutionContext executionContext,
    IClock clock)
    : ICommandHandler<DeleteProductCommand, ProductDeletedResult>
{
    public async Task<ProductDeletedResult> HandleAsync(
        DeleteProductCommand command,
        CancellationToken cancellationToken)
    {
        CatalogAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CatalogPermissions.ProductManage);

        var product = await repository.FindAsync(
            command.TenantId, new ProductId(command.ProductId), cancellationToken)
            ?? throw ProductNotFound.For(command.ProductId);

        // El mismo contrato que el PUT: quien borra lo que leyó, no lo que otro cambió después. El token de concurrencia
        // de la fila cubre la carrera entre esta lectura y el commit (CatalogUnitOfWork la traduce a 412).
        if (product.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The product changed after it was loaded.");
        }

        // Todas las variantes, inactivas incluidas: una desactivada también puede estar en una cotización o una venta.
        var variantIds = product.Variants.Select(variant => variant.Id.Value).ToArray();
        var fileIds = product.Gallery.Select(image => image.FileId).Distinct().ToArray();
        var now = clock.UtcNow;

        // La limpieza va dentro de la transacción y antes del Remove: lee el código y el nombre de las variantes del
        // catálogo para congelarlos en las líneas que se quedan.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        // Antes de escribir nada: el throw sólo deshace una transacción vacía. Un movimiento de WMS que se confirme después de
        // esta consulta y antes del commit es el riesgo que el PUT ya acepta (plan 2026-10-20-variantes-handoff §11.4).
        var usedByWms = await wmsUsage.FindUsedByWmsAsync(command.TenantId, variantIds, cancellationToken);
        if (usedByWms.Count > 0)
        {
            throw ProductInUse.Create();
        }

        await cleanup.ApplyAsync(command.TenantId, variantIds, now, cancellationToken);

        repository.Remove(product);
        imageReleasePublisher.Publish(command.TenantId, fileIds, now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "catalog.product.deleted",
            product.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ProductDeletedResult(true);
    }
}
