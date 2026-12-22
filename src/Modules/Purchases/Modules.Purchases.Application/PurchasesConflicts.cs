using BuildingBlocks.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Las respuestas de «no se puede» de los handlers, por tipo y no por status (el mapeo vive en <c>ApiExceptionHandler</c>).
/// </summary>
internal static class PurchasesConflicts
{
    /// <summary>Código existente de Suppliers (D-3): Compras no inventa uno propio para «ese proveedor no está».</summary>
    public const string SupplierNotFoundCode = "suppliers.supplier.not_found";

    // Las búsquedas van acotadas al tenant del llamador: «no encontrada» es «no está entre tus órdenes».
    public static ResourceNotFoundException NotFound(Guid id) =>
        new(PurchasesErrorCodes.NotFound, $"Purchase order '{id}' was not found.");

    public static ResourceNotFoundException SupplierNotFound(Guid id) =>
        new(SupplierNotFoundCode, $"Supplier '{id}' was not found.");

    /// <summary>404: la línea no es de la orden (tarjeta 613).</summary>
    public static ResourceNotFoundException LineNotFound(Guid lineId) =>
        new(PurchasesErrorCodes.LineNotFound, $"Purchase order line '{lineId}' was not found.");

    /// <summary>Código que ya existe en Catalog: Compras no inventa uno propio para «ese producto no está» (tarjeta 615).</summary>
    public const string ProductNotFoundCode = "catalog.product.not_found";

    /// <summary>404: el producto no es del tenant (tarjeta 615).</summary>
    public static ResourceNotFoundException ProductNotFound(Guid productId) =>
        new(ProductNotFoundCode, $"Product '{productId}' was not found.");

    /// <summary>404: el vínculo no es del tenant, o es pendiente o huérfano y no pertenece a ningún producto (tarjeta 615).</summary>
    public static ResourceNotFoundException SupplierProductNotFound(Guid id) =>
        new(PurchasesErrorCodes.SupplierProductNotFound, $"Supplier product '{id}' was not found.");

    /// <summary>404: ese proveedor no tiene vínculo con la variante propia: no hay de dónde sacar el código ni el costo (tarjeta 617).</summary>
    public static ResourceNotFoundException SupplierProductNotFound(Guid supplierId, Guid variantId) =>
        new(PurchasesErrorCodes.SupplierProductNotFound, $"Supplier '{supplierId}' has no supplier product for variant '{variantId}'.");

    /// <summary>409: la revisión del producto ya no está pendiente (tarjeta 619, D-6): la resolvió otra persona, nunca existió o un origen ya no está en ella.</summary>
    public static ResourceConflictException ProductReviewResolved() =>
        new(PurchasesErrorCodes.ProductReviewResolved, "The product has no pending review: it may have been resolved already.");

    /// <summary>412: el vínculo cambió después de que la pantalla lo leyó (tarjeta 615).</summary>
    public static RequestConcurrencyException SupplierProductStale() =>
        new("concurrency.conflict", "The supplier product changed after it was loaded.");

    /// <summary>422: la orden tiene líneas confirmadas sin producto propio; se vinculan antes de recibir (tarjeta 613).</summary>
    public static PurchasesDomainException LinesUnlinked() =>
        new(PurchasesErrorCodes.LinesUnlinked, "The purchase order has lines without an own product: link them before receiving.");

    public static ResourceConflictException NotDraft() =>
        new(PurchasesErrorCodes.NotDraft, "Only a draft purchase order can be edited or deleted.");

    public static ResourceConflictException InvalidTransition() =>
        new(PurchasesErrorCodes.InvalidTransition, "The purchase order status does not allow this action.");

    /// <summary>409: reenviar el correo sólo vale desde que la orden se envió y mientras no esté cancelada.</summary>
    public static ResourceConflictException EmailNotAllowed() =>
        new(PurchasesErrorCodes.EmailNotAllowed, "The purchase order status does not allow resending its email.");

    /// <summary>422: no hay a quién escribirle. El proveedor se corrige en su ficha, no acá.</summary>
    public static PurchasesDomainException SupplierEmailMissing() =>
        new(PurchasesErrorCodes.SupplierEmailMissing, "The supplier has no email address.");

    public static RequestConcurrencyException Stale() =>
        new("concurrency.conflict", "The purchase order changed after it was loaded.");

    /// <summary>
    /// D-1: el 409 sale de acá, antes de llamar al dominio. Editar y borrar responden <c>not_draft</c>; el resto,
    /// <c>invalid_transition</c>. El dominio repite la guarda como última red.
    /// </summary>
    public static void EnsureAllowed(PurchaseOrder order, PurchaseOrderAction action)
    {
        if (order.AllowedActions().Contains(action))
        {
            return;
        }

        throw action is PurchaseOrderAction.Edit or PurchaseOrderAction.Delete ? NotDraft() : InvalidTransition();
    }

    public static void EnsureVersion(PurchaseOrder order, long expected)
    {
        if (order.Version != expected)
        {
            throw Stale();
        }
    }
}
