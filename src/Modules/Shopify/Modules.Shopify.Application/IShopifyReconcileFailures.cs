namespace Modules.Shopify.Application;

/// <summary>
/// Tarjeta gXTzsqKn, caso 4: cuántas corridas seguidas falló de forma transitoria cada pedido de la conciliación con el mismo
/// <c>updated_at</c>. Un pedido cuyo fallo «transitorio» es en realidad determinista (Quotations lo rechaza siempre) frenaba la ventana
/// para siempre; con este contador la conciliación lo aparta al llegar al umbral. Va por <c>INSERT … ON CONFLICT</c> directo, que se
/// confirma en el acto y <b>fuera</b> de la unidad de trabajo del pedido, la cual se descarta justamente cuando el pedido falla. El
/// contador vive en la base y no en memoria: sobrevive al reinicio y lo comparten las réplicas. Todo método lleva <c>tenantId</c>.
/// </summary>
public interface IShopifyReconcileFailures
{
    /// <summary>Anota una falla del pedido y devuelve las fallas seguidas para ese <paramref name="updatedAt"/>: la cuenta vuelve a 1 si
    /// el <c>updated_at</c> cambió respecto del último que falló.</summary>
    Task<int> RecordAsync(
        Guid tenantId, Guid connectionId, long shopifyOrderId, DateTimeOffset updatedAt, string errorType, CancellationToken cancellationToken);

    /// <summary>El pedido se aplicó bien: se olvida su cuenta.</summary>
    Task ClearAsync(Guid tenantId, Guid connectionId, long shopifyOrderId, CancellationToken cancellationToken);

    /// <summary>Los pedidos de la conexión con al menos <paramref name="threshold"/> fallas seguidas para su <c>updated_at</c> anotado.</summary>
    Task<IReadOnlyList<ShopifyParkedOrder>> ListParkedAsync(
        Guid tenantId, Guid connectionId, int threshold, CancellationToken cancellationToken);
}

/// <summary>Un pedido apartado: el <c>updated_at</c> con el que falló y el tipo de su última excepción (nunca su mensaje).</summary>
public sealed record ShopifyParkedOrder(long ShopifyOrderId, DateTimeOffset UpdatedAt, string ErrorType);

/// <summary>Lo que Infrastructure saca de <c>Shopify:Reconcile</c> y la conciliación necesita: tras cuántas corridas seguidas con el mismo
/// <c>updated_at</c> se aparta un pedido que falla.</summary>
public sealed record ShopifyReconcileLimits(int MaxTransientFailuresPerOrder);
