using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wholesale.Domain;

namespace Modules.Wholesale.Application;

public sealed record DeleteDistributorCommand(Guid TenantId, Guid DistributorId, long ExpectedVersion) : ICommand<bool>;

/// <summary>
/// Borra una relación con su invitación (el link pasa a 404): invitada siempre (D-14); aceptada sólo si nunca hizo pedidos
/// (spec 2026-12-07), y entonces el proveedor del distribuidor queda sin vínculo en la misma transacción. Los pedidos se miran
/// antes de abrirla y otra vez bajo el candado del cliente, en sentencia aparte: así se ve un pedido que estaba guardando.
/// </summary>
public sealed class DeleteDistributorHandler(
    IExecutionContext executionContext,
    IClock clock,
    IDistributorRepository distributors,
    IWholesaleDistributorOrders orders,
    IWholesaleSupplierLinker supplierLinker,
    IWholesaleUnitOfWork unitOfWork,
    IWholesaleAuditPublisher auditPublisher)
    : ICommandHandler<DeleteDistributorCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteDistributorCommand command, CancellationToken cancellationToken)
    {
        WholesaleAuthorization.EnsureAuthorized(executionContext, command.TenantId, WholesalePermissions.DistributorManage);
        var distributor = await distributors.GetAsync(command.TenantId, new DistributorId(command.DistributorId), cancellationToken)
            ?? throw WholesaleConflicts.DistributorNotFound(command.DistributorId);
        WholesaleConflicts.EnsureVersion(distributor.Version, command.ExpectedVersion);
        WholesaleConflicts.EnsureAllowed(distributor, DistributorAction.Delete);

        // El tenant y el cliente nacen juntos al aceptar: invitada no tiene ninguno y no hay pedidos ni vínculo que mirar.
        var accepted = distributor is { DistributorTenantId: { } buyer, CustomerId: { } customer }
            ? (BuyerTenantId: buyer, CustomerId: customer)
            : ((Guid BuyerTenantId, Guid CustomerId)?)null;
        if (accepted is { } relationship)
        {
            await EnsureWithoutOrdersAsync(command.TenantId, relationship.BuyerTenantId, cancellationToken);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (accepted is { } linked)
        {
            await unitOfWork.LockCustomerReferencesAsync(command.TenantId, linked.CustomerId, cancellationToken);
            await EnsureWithoutOrdersAsync(command.TenantId, linked.BuyerTenantId, cancellationToken);
            await supplierLinker.UnlinkSupplierAsync(
                linked.BuyerTenantId, command.TenantId, executionContext.SubjectId, cancellationToken);
        }

        distributor.EnsureDeletable(hasWholesaleOrders: false);
        distributors.Remove(distributor);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            WholesaleAuditActions.DistributorDeleted,
            WholesaleAuditActions.Resources.Distributor,
            distributor.Id.ToString(),
            "success",
            [],
            clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return true;
    }

    private async Task EnsureWithoutOrdersAsync(
        Guid tenantId, Guid distributorTenantId, CancellationToken cancellationToken)
    {
        if (await orders.AnyAsync(tenantId, distributorTenantId, cancellationToken))
        {
            throw WholesaleConflicts.HasOrders();
        }
    }
}
