using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// El único lugar que decide qué es el <c>ownProduct</c> de un vínculo (tarjeta 611), para que el catálogo del mayorista y la
/// respuesta del alta no lo calculen distinto. Un pendiente usa el nombre y el código que se eligieron; uno vinculado, los
/// actuales del catálogo propio. Un vínculo cuya variante ya no existe (un <c>PUT</c> de producto o la sincronización de Shopify
/// borraron la variante sin pasar por la limpieza) no devuelve nada: se lee como «sin vincular» y el próximo alta reutiliza la
/// fila.
/// </summary>
public sealed class OwnProductResolver(IPurchasesCatalogLookup catalog)
{
    /// <summary>
    /// El producto propio de cada vínculo <b>de mayorista</b>, por <see cref="SupplierProduct.SupplierVariantId"/>. Sin entrada = sin
    /// vincular. Un vínculo externo no tiene variante del proveedor con qué indexarse y no entra (tarjeta 615): se resuelve de a uno
    /// con <see cref="ResolveAsync(Guid, SupplierProduct, CancellationToken)"/>.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, OwnProductDto>> ResolveAsync(
        Guid tenantId, IReadOnlyCollection<SupplierProduct> links, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        var wholesaler = links.Where(link => link.SupplierVariantId is not null).ToList();
        var variants = await VariantsAsync(tenantId, wholesaler, cancellationToken);

        var resolved = new Dictionary<Guid, OwnProductDto>();
        foreach (var link in wholesaler)
        {
            if (Resolve(link, variants) is { } own)
            {
                resolved[link.SupplierVariantId!.Value] = own;
            }
        }

        return resolved;
    }

    /// <summary>El producto propio de un solo vínculo (de mayorista o externo), o <c>null</c> si es huérfano.</summary>
    public async Task<OwnProductDto?> ResolveAsync(Guid tenantId, SupplierProduct link, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        return Resolve(link, await VariantsAsync(tenantId, [link], cancellationToken));
    }

    private async Task<IReadOnlyDictionary<Guid, PurchasesVariantRef>> VariantsAsync(
        Guid tenantId, IReadOnlyCollection<SupplierProduct> links, CancellationToken cancellationToken)
    {
        var linkedVariantIds = links.Where(link => link.VariantId is not null).Select(link => link.VariantId!.Value).Distinct().ToArray();
        return linkedVariantIds.Length == 0
            ? new Dictionary<Guid, PurchasesVariantRef>()
            : await catalog.FindVariantsAsync(tenantId, linkedVariantIds, cancellationToken);
    }

    private static OwnProductDto? Resolve(SupplierProduct link, IReadOnlyDictionary<Guid, PurchasesVariantRef> variants)
    {
        if (link.IsPending)
        {
            return new OwnProductDto(null, link.NewProductCode!, link.NewProductName!, Pending: true);
        }

        return variants.TryGetValue(link.VariantId!.Value, out var variant)
            ? new OwnProductDto(variant.VariantId, variant.Code, variant.Name, Pending: false)
            : null;
    }
}
