namespace Modules.Shopify.Infrastructure.Persistence;

/// <summary>Tarjeta gXTzsqKn, caso 4: las corridas seguidas de la conciliación en que un pedido falló de forma transitoria con el mismo
/// <c>updated_at</c>. Se escribe por SQL (<c>INSERT … ON CONFLICT DO UPDATE</c>, <see cref="ShopifyReconcileFailures"/>) fuera de la
/// unidad de trabajo del pedido, que se descarta al fallar; acá sólo se mapea, para que la migración cree la tabla. Sólo el tipo de la
/// excepción, nunca su mensaje: nada del comprador.</summary>
internal sealed class ShopifyReconcileOrderFailure
{
    public const int ErrorTypeMaxLength = 128;

    public Guid TenantId { get; set; }

    public Guid ConnectionId { get; set; }

    public long ShopifyOrderId { get; set; }

    /// <summary>El <c>updated_at</c> del pedido en la última falla: si Shopify lo cambia, la cuenta vuelve a 1.</summary>
    public DateTimeOffset ShopifyUpdatedAt { get; set; }

    public int Failures { get; set; }

    public string LastErrorType { get; set; } = string.Empty;

    public DateTimeOffset FirstFailedAt { get; set; }

    public DateTimeOffset LastFailedAt { get; set; }
}
