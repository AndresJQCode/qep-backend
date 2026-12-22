using BuildingBlocks.Application;
using Modules.Suppliers.Domain;
using Modules.Tenancy.Application;

namespace Modules.Suppliers.Application;

public sealed record DeleteSupplierCommand(Guid TenantId, Guid SupplierId) : ICommand<bool>;

/// <summary>
/// Spec 2026-12-08: elimina un proveedor con sus cuentas y contactos, sólo si no está vinculado a un mayorista ni tiene
/// órdenes de compra (de cualquier estado). Las órdenes se miran antes de abrir la transacción y otra vez bajo el candado del
/// proveedor, en sentencia aparte: así se ve una orden que estaba guardando. Los vínculos del proveedor con productos propios
/// (tarjeta 611) se borran con él, bajo el candado. Sin <c>If-Match</c> (contrato): el token
/// <c>Version</c> del agregado igual frena una escritura simultánea sobre la misma fila.
/// </summary>
public sealed class DeleteSupplierHandler(
    IExecutionContext executionContext,
    IClock clock,
    ISupplierRepository repository,
    ISupplierPurchaseOrders purchaseOrders,
    ISupplierDeletionCleanup deletionCleanup,
    ISuppliersUnitOfWork unitOfWork,
    ISuppliersAuditPublisher auditPublisher)
    : ICommandHandler<DeleteSupplierCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteSupplierCommand command, CancellationToken cancellationToken)
    {
        SuppliersAuthorization.EnsureAuthorized(executionContext, command.TenantId, SuppliersPermissions.Manage);
        var supplier = await repository.GetAsync(command.TenantId, new SupplierId(command.SupplierId), cancellationToken)
            ?? throw SupplierNotFound.For(command.SupplierId);

        // Vinculado va antes que las órdenes: es la razón de fondo y no cuesta consulta.
        if (supplier.LinkedTenantId is not null)
        {
            throw SupplierConflicts.Linked();
        }

        await EnsureWithoutOrdersAsync(command, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockSupplierReferencesAsync(command.TenantId, command.SupplierId, cancellationToken);
        await EnsureWithoutOrdersAsync(command, cancellationToken);

        // Tarjeta 611: los vínculos con productos propios se borran con el proveedor; no lo impiden. Ya con el candado exclusivo:
        // ningún vínculo nuevo puede entrar mientras tanto (PurchasesUnitOfWork toma el compartido).
        await deletionCleanup.RemoveLinksAsync(command.TenantId, command.SupplierId, cancellationToken);

        repository.Remove(supplier);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            SupplierAuditActions.Deleted,
            supplier.Id.ToString(),
            "success",
            clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    private async Task EnsureWithoutOrdersAsync(DeleteSupplierCommand command, CancellationToken cancellationToken)
    {
        if (await purchaseOrders.AnyAsync(command.TenantId, command.SupplierId, cancellationToken))
        {
            throw SupplierConflicts.InUse();
        }
    }
}
