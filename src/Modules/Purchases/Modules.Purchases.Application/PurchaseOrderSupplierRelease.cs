using BuildingBlocks.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Spec 2026-12-09 §2.5: el mayorista se eliminó, y las órdenes de compra que otros tenants le hicieron se conservan sin el vínculo:
/// pasan al modo externo (<c>IsLinked == false</c>) con su estado y sus líneas. Escritura del sistema sobre el agregado, como
/// <c>SupplierLinking.UnlinkAsync</c>: sube la <c>version</c> y audita en el tenant del distribuidor con actor
/// <see cref="Guid.Empty"/>. No agrega una entrada al historial de la orden (D7 del spec).
/// </summary>
public sealed class PurchaseOrderSupplierRelease(
    IPurchaseOrderRepository repository,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    IClock clock)
{
    /// <summary>Suelta el vínculo de cada orden cuyo mayorista es <paramref name="supplierTenantId"/> y devuelve cuántas tocó.</summary>
    public async Task<int> ReleaseAsync(Guid supplierTenantId, CancellationToken cancellationToken)
    {
        var orders = await repository.ListBySupplierTenantAsync(supplierTenantId, cancellationToken);
        var now = clock.UtcNow;
        var released = 0;
        foreach (var order in orders)
        {
            if (!order.ReleaseSupplierTenant(now))
            {
                continue;
            }

            auditPublisher.Publish(
                order.TenantId,
                Guid.Empty,
                PurchasesAuditActions.SupplierTenantReleased,
                PurchasesAuditActions.Resources.PurchaseOrder,
                order.Id.ToString(),
                "success",
                [],
                now);
            released++;
        }

        if (released > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return released;
    }
}
