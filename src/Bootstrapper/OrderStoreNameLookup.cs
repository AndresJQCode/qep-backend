using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Shopify.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-05 §3.4: el adaptador de <see cref="IOrderStoreNameLookup"/>, el <c>storeName</c> de la fila de pedidos. Sólo
/// <see cref="OrderSource.Shopify"/> tiene tienda: el <c>shopId</c> sale de la clave externa con
/// <see cref="ShopifyOrderImporter.ShopIdOf"/> (el formato vive en Shopify) y el nombre, de la conexión <c>shopify</c> del tenant
/// con ese <c>shopId</c>: <c>shopName</c> o, sin él, el nombre de la conexión, como <c>GetShopifyInstall</c>; sin los dos,
/// <c>shopDomain</c>. Con dos conexiones del mismo <c>shopId</c> (un reenlace) gana la <c>Active</c> y, entre iguales, la más
/// reciente. Una conexión borrada no deja de dónde sacar el nombre (<c>shopify.stores</c> no guarda el <c>shopId</c>): esa clave
/// no aparece. Una lectura por página, sin tracking (hay tope de 20 conexiones por proveedor). El perfil de la tienda
/// (<c>shopProfile</c>) no se lee: lleva datos del comerciante.
/// </summary>
internal sealed class OrderStoreNameLookup(IIntegrationConnectionRepository connections) : IOrderStoreNameLookup
{
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>(StringComparer.Ordinal);

    public async Task<IReadOnlyDictionary<string, string>> FindAsync(
        Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(externalKeys);
        if (source != OrderSource.Shopify)
        {
            return None;
        }

        var keys = externalKeys
            .Select(key => (Key: key, ShopId: ShopifyOrderImporter.ShopIdOf(key)))
            .Where(entry => entry.ShopId is not null)
            .ToArray();
        if (keys.Length == 0)
        {
            return None;
        }

        var names = (await connections.ListAsync(tenantId, cancellationToken))
            // El repositorio ya filtra por tenant; se revalida acá (aislamiento en dos capas).
            .Where(connection => connection.TenantId == tenantId
                && string.Equals(connection.ProviderKey, IntegrationProviders.Shopify.Key, StringComparison.Ordinal)
                && connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopId) is { Length: > 0 })
            .GroupBy(connection => connection.Fields[ShopifyFieldKeys.ShopId], StringComparer.Ordinal)
            .Select(group => (ShopId: group.Key, Name: DisplayName(group
                .OrderByDescending(connection => connection.Status == ConnectionStatus.Active)
                .ThenByDescending(connection => connection.CreatedAt)
                .First())))
            .Where(entry => entry.Name is not null)
            .ToDictionary(entry => entry.ShopId, entry => entry.Name!, StringComparer.Ordinal);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, shopId) in keys)
        {
            if (names.TryGetValue(shopId!, out var name))
            {
                result[key] = name;
            }
        }

        return result;
    }

    // El mismo criterio de GetShopifyInstall (shopName o, sin él, el nombre de la conexión), con shopDomain de último recurso.
    private static string? DisplayName(IntegrationConnection connection) =>
        connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopName) is { Length: > 0 } shopName ? shopName
        : !string.IsNullOrWhiteSpace(connection.Name) ? connection.Name
        : connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopDomain) is { Length: > 0 } shopDomain ? shopDomain
        : null;
}
