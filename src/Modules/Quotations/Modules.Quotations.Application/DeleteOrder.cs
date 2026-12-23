using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary><paramref name="ExpectedVersion"/> es el <c>If-Match</c>: el <c>Order.Version</c> que la pantalla cargó.</summary>
public sealed record DeleteOrderCommand(Guid TenantId, Guid OrderId, long ExpectedVersion) : ICommand<bool>;

/// <summary>
/// Elimina un pedido sin consecuencias (tarjeta 606, spec 2026-12-22): borrado lógico, auditoría atómica y
/// <c>quotations.order.deleted.v1</c> para que Pipeline quite su foto y el WMS suelte lo apartado, todo en un solo guardado.
///
/// Orden de las guardas: permiso, pedido, el 409 y por último la versión. El 409 va antes del 412: a quien tiene la pantalla
/// vieja le sirve más saber que ya no se puede eliminar. Los dos puertos se preguntan sólo cuando el agregado ya dijo que sí.
///
/// La cotización de origen y el negocio no se tocan (DP-3).
/// </summary>
public sealed class DeleteOrderHandler(
    IOrderRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditRecorder auditRecorder,
    IQuotationLifecycleEventPublisher lifecycleEvents,
    IExternalInvoiceStatus externalInvoices,
    IOrderDeletionBlockers blockers,
    IExecutionContext executionContext,
    IClock clock)
    : ICommandHandler<DeleteOrderCommand, bool>
{
    public const string AuditAction = "quotation.order.deleted";

    // El contrato pide el prefijo `quotations.` y no el `order.` del resto de los códigos del pedido (spec D-1).
    public const string NotDeletableCode = "quotations.order.not_deletable";

    public async Task<bool> HandleAsync(DeleteOrderCommand command, CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, OrdersPermissions.OrderManage);

        var order = await repository.FindByIdAsync(
            command.TenantId, new OrderId(command.OrderId), cancellationToken)
            ?? throw OrderNotFound.ById(command.OrderId);

        if (!order.CanBeDeleted
            || await externalInvoices.HasOpenInvoiceAsync(command.TenantId, command.OrderId, cancellationToken)
            || await blockers.AnyAsync(command.TenantId, command.OrderId, cancellationToken))
        {
            throw new ResourceConflictException(
                NotDeletableCode,
                "Only an untouched order from a quotation or created by hand, with no invoice, guide or warehouse work, can be deleted.");
        }

        if (order.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The order changed after it was loaded.");
        }

        var now = clock.UtcNow;

        order.Delete(now);
        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, AuditAction, order.Id.ToString(), now);
        lifecycleEvents.PublishOrderDeleted(order, now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
