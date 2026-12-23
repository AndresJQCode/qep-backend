using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ConfirmProductReviewCommand(Guid TenantId, Guid VariantId) : ICommand<bool>;

/// <summary>
/// «Son el mismo producto» (tarjeta 619, CA-2): vincula todos los orígenes pendientes con el producto revisado y el producto sale de
/// la lista. Es un <c>split</c> sin movimientos y lo resuelve <see cref="ProductReviewResolver"/>. Orden de las guardas: 403
/// (<c>purchases.order.manage</c> en el tenant activo, nunca 404), 404 <c>catalog.product.not_found</c> si la variante no es del
/// tenant y 409 <c>purchases.product_review.resolved</c> si no tiene revisión pendiente (otra persona la resolvió a la vez, CA-6). Va
/// sin <c>If-Match</c>: el 409 cumple ese papel.
/// </summary>
public sealed class ConfirmProductReviewHandler(IExecutionContext executionContext, ProductReviewResolver resolver)
    : ICommandHandler<ConfirmProductReviewCommand, bool>
{
    public async Task<bool> HandleAsync(ConfirmProductReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);

        await resolver.ResolveAsync(command.TenantId, command.VariantId, [], cancellationToken);
        return true;
    }
}
