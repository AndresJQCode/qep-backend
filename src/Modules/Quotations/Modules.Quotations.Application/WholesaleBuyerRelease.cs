using BuildingBlocks.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Spec 2026-12-09 §2.5: el distribuidor que hizo la orden de compra se eliminó, y los pedidos mayoristas que creó en OTRO tenant (el
/// mayorista) se conservan sin el vínculo. Es una escritura del sistema sobre el agregado, como <c>SupplierLinking.UnlinkAsync</c>:
/// no mira permisos ni <see cref="IExecutionContext"/> (no hay una persona detrás), sube la <c>version</c> del pedido y audita en el
/// tenant del mayorista con actor <see cref="Guid.Empty"/> (precedente D-22 de <c>IWholesaleOrderGateway</c>). No agrega una entrada
/// al historial del pedido: ese texto es de producto (D7 del spec).
/// </summary>
public sealed class WholesaleBuyerRelease(
    IOrderRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IClock clock)
{
    /// <summary>La acción de auditoría, en el tenant del mayorista.</summary>
    public const string AuditAction = "quotation.order.wholesale_buyer_released";

    /// <summary>Suelta el vínculo de cada pedido cuyo comprador es <paramref name="buyerTenantId"/> y devuelve cuántos tocó. Con
    /// ninguno, no escribe nada.</summary>
    public async Task<int> ReleaseAsync(Guid buyerTenantId, CancellationToken cancellationToken)
    {
        var orders = await repository.ListByWholesaleBuyerAsync(buyerTenantId, cancellationToken);
        var now = clock.UtcNow;
        var released = 0;
        foreach (var order in orders)
        {
            if (!order.ReleaseWholesaleBuyer(now))
            {
                continue;
            }

            auditPublisher.Publish(order.TenantId, Guid.Empty, AuditAction, order.Id.ToString(), "success", now);
            released++;
        }

        if (released > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return released;
    }
}
