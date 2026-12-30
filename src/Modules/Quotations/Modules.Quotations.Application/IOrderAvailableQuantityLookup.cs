namespace Modules.Quotations.Application;

/// <summary>
/// Lo disponible de cada variante para el detalle del pedido (tarjeta 939): existencias propias que no están reservadas por
/// otros pedidos. Puerto propio de Quotations, de sólo lectura; el adaptador vive en <c>Bootstrapper</c>, así que el módulo no
/// sabe de dónde salen.
/// </summary>
public interface IOrderAvailableQuantityLookup
{
    /// <summary>
    /// Por id de variante, sólo las del tenant que tienen saldo: una sin saldo no aparece, y lo reservado de más viene en
    /// negativo. <c>null</c> cuando el tenant no lleva inventario.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, decimal>?> FindAvailableAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}
