using BuildingBlocks.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record DeleteSupplierProductCommand(Guid TenantId, Guid Id, long ExpectedVersion) : ICommand<bool>;

/// <summary>
/// Quita un vínculo (tarjeta 615, CA-5): no toca stock ni órdenes (las líneas guardan su propia <c>variant_id</c>), no mira si hay
/// órdenes abiertas y no promueve a otro proveedor como preferido. Después, el catálogo del mayorista trae <c>ownProduct: null</c> y la
/// siguiente compra vuelve a preguntar. Un vínculo pendiente o huérfano también se puede quitar. Orden de las guardas: 403
/// (<c>purchases.order.manage</c> en el tenant activo), 404 <c>purchases.supplier_product.not_found</c> y 412. Va en una transacción con
/// el candado de la variante propia primero y la fila bloqueada después (tarjeta 680: se turna con el alta y el cambio de preferido de
/// esa variante), y la auditoría (<c>purchases.supplier_product.deleted</c>) en el mismo guardado.
/// </summary>
public sealed class DeleteSupplierProductHandler(
    IExecutionContext executionContext,
    IClock clock,
    ISupplierProductRepository supplierProducts,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher)
    : ICommandHandler<DeleteSupplierProductCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteSupplierProductCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);

        // Sin la variante no se sabe qué candado tomar: se lee primero, sin rastreo y fuera de la transacción.
        var id = new SupplierProductId(command.Id);
        var found = await supplierProducts.FindAsync(command.TenantId, id, cancellationToken)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.Id);

        // Sin confirmar la transacción, liberarla deshace todo: un 404 o un 412 no dejan nada a medias.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // El candado de la variante va antes que la fila (el orden de SetPreferredSupplierProductHandler y SupplierCostRecorder): al
        // revés se abrazaría con ellos. Así quitar el preferido se turna con el alta que decide quién queda preferido. Un pendiente no
        // tiene variante y no toma nada.
        if (found.VariantId is { } variantId)
        {
            await supplierProducts.LockVariantsAsync(command.TenantId, [variantId], cancellationToken);
        }

        // Se relee con la fila bloqueada: durante la espera pudo quitarse (404) o cambiar, incluso de variante, que sube la versión (412).
        var link = await supplierProducts.FindForUpdateAsync(command.TenantId, id, cancellationToken)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.Id);
        if (link.Version != command.ExpectedVersion)
        {
            throw PurchasesConflicts.SupplierProductStale();
        }

        supplierProducts.Remove(link);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            PurchasesAuditActions.SupplierProductDeleted,
            PurchasesAuditActions.Resources.SupplierProduct,
            link.Id.ToString(),
            "success",
            [],
            clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }
}
