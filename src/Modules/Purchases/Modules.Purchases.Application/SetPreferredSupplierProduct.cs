using BuildingBlocks.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record SetPreferredSupplierProductCommand(Guid TenantId, Guid Id, long ExpectedVersion)
    : ICommand<ProductSuppliersDto>;

/// <summary>
/// Cambia el proveedor preferido de una variante propia (tarjeta 615, CA-2) y devuelve <b>toda la lista del producto</b>: marcar uno
/// cambia también la <c>version</c> del anterior. Orden de las guardas: 403 (<c>purchases.order.manage</c> en el tenant activo), 404
/// <c>purchases.supplier_product.not_found</c> (un vínculo pendiente o huérfano no pertenece a ningún producto) y 412.
/// <para>En una transacción: lee el vínculo, toma el candado de su variante, carga los de la variante con <c>FOR UPDATE</c> ordenados por
/// <c>id</c>, compara la versión, <b>desmarca el anterior y guarda, marca el nuevo y guarda</b> y audita. Son dos guardados porque el
/// índice único parcial se comprueba fila a fila y EF no sabe ordenar esos dos <c>UPDATE</c>; es una sola transacción, así que nadie ve
/// cero ni dos preferidos. Marcar el que ya lo es es 200 sin cambios ni auditoría. Quitar el preferido no promueve a otro.</para>
/// </summary>
public sealed class SetPreferredSupplierProductHandler(
    IExecutionContext executionContext,
    IClock clock,
    ISupplierProductRepository supplierProducts,
    IPurchasesCatalogLookup catalog,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    ProductSuppliersReader reader)
    : ICommandHandler<SetPreferredSupplierProductCommand, ProductSuppliersDto>
{
    public async Task<ProductSuppliersDto> HandleAsync(SetPreferredSupplierProductCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);

        var id = new SupplierProductId(command.Id);
        // Para saber a qué variante (y a qué producto) pertenece; un pendiente o un huérfano no pertenece a ninguno: 404.
        var found = await supplierProducts.FindAsync(command.TenantId, id, cancellationToken);
        if (found?.VariantId is not { } variantId
            || !(await catalog.FindVariantsAsync(command.TenantId, [variantId], cancellationToken)).TryGetValue(variantId, out var variant))
        {
            throw PurchasesConflicts.SupplierProductNotFound(command.Id);
        }

        // Sin confirmar la transacción, liberarla deshace todo: un 412 no deja nada a medias. El candado de la variante va antes que sus filas.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await supplierProducts.LockVariantsAsync(command.TenantId, [variantId], cancellationToken);
        var rows = await supplierProducts.ListByVariantForUpdateAsync(command.TenantId, variantId, cancellationToken);
        // Si mientras tanto el vínculo cambió de variante o se quitó, ya no es de esta lista.
        var target = rows.FirstOrDefault(row => row.Id == id)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.Id);
        if (target.Version != command.ExpectedVersion)
        {
            throw PurchasesConflicts.SupplierProductStale();
        }

        if (!target.IsPreferred)
        {
            var now = clock.UtcNow;
            var previous = rows.FirstOrDefault(row => row.IsPreferred);
            if (previous is not null)
            {
                previous.SetPreferred(false, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            target.SetPreferred(true, now);
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.SupplierProductPreferredChanged,
                PurchasesAuditActions.Resources.SupplierProduct,
                target.Id.ToString(),
                "success",
                ["isPreferred"],
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return await reader.ReadAsync(command.TenantId, variant.ProductId, cancellationToken)
            ?? throw PurchasesConflicts.ProductNotFound(variant.ProductId);
    }
}
