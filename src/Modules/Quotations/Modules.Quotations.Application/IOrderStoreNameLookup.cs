using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// El nombre visible de la tienda de origen de pedidos externos, por su clave externa (spec 2026-12-05 §3.4). Quotations no sabe
/// de Shopify ni de Integrations: para <see cref="OrderSource.Shopify"/> la clave es <c>"{shopId}:{shopifyOrderId}"</c> y el
/// nombre vive en la conexión de Integrations. Por lote, porque la lista resuelve toda la página de una vez. Una clave sin tienda
/// resoluble (conexión borrada, otro origen) no aparece en el diccionario. Adaptador en Bootstrapper, como
/// <see cref="IQuotationCustomerLookup"/>.
/// </summary>
public interface IOrderStoreNameLookup
{
    Task<IReadOnlyDictionary<string, string>> FindAsync(
        Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken);
}
