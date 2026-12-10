using BuildingBlocks.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Shopify.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using IntegrationsShopProfile = Modules.Integrations.Application.Shopify.ShopifyShopProfile;
using ShopifyShopAddress = Modules.Shopify.Application.ShopifyShopAddress;
using ShopifyShopProfile = Modules.Shopify.Application.ShopifyShopProfile;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-10-15 §5.2 y §5.3: de qué tenant y conexión es una tienda. El único punto donde Shopify e Integrations se tocan
/// por las conexiones, como <see cref="MessagingConnectionDirectory"/>. Cross-tenant a propósito (el webhook y el cron no tienen
/// tenant): cada lectura que sigue a la ruta va con el <c>tenantId</c> de la ruta.
/// <para>La ruta vuelve en cualquier estado: una conexión <c>Paused</c> o <c>NeedsAttention</c> sale con
/// <see cref="ShopifyConnectionRef.IsOperational"/> en <c>false</c>, para que un <c>app/uninstalled</c> o un pedido de una
/// tienda pausada actualicen el espejo en vez de perderse como <c>unknown_shop</c>. Los campos (el id de la tienda) se leen del
/// repositorio, que no mira el estado; el token, sólo de una conexión operativa.</para>
/// <para>Spec 2026-11-12 §6.4 (D7): con <c>tokenExpiresAt</c> vencido —el worker de Integrations va tarde— la conexión sigue
/// operativa y sale sin token. No se la vuelve no operativa porque el redact la daría por desinstalada y la ingesta dejaría de
/// importar; sólo la conciliación, que llama a la Admin API, salta la corrida. <see cref="ListOperationalAsync"/> no la lista.</para>
/// </summary>
internal sealed class ShopifyConnectionDirectory(
    IConnectionRoutes routes,
    IIntegrationConnectionRepository repository,
    IIntegrationConnections connections,
    ITenantModules tenantModules,
    ITenantDeletionState deletionState,
    IClock clock) : IShopifyConnectionDirectory
{
    private static string Provider => IntegrationProviders.Shopify.Key;

    public async Task<ShopifyConnectionRef?> FindByShopDomainAsync(string shopDomain, CancellationToken cancellationToken)
    {
        // La ruta guarda el dominio como lo normalizó el enlace (ShopifyShopDomain.TryNormalize): recortado y en minúsculas.
        var domain = shopDomain?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(domain))
        {
            return null;
        }

        return await routes.FindAsync(Provider, domain, cancellationToken) is { } route
            ? await ToRefAsync(route, domain, cancellationToken)
            : null;
    }

    public async Task<IReadOnlyList<ShopifyConnectionRef>> ListOperationalAsync(CancellationToken cancellationToken)
    {
        var result = new List<ShopifyConnectionRef>();
        foreach (var route in await routes.ListByProviderAsync(Provider, cancellationToken))
        {
            if (route.Status == ConnectionStatus.Active
                && await ToRefAsync(route, shopDomain: null, cancellationToken) is { IsOperational: true, AccessToken: not null } connection)
            {
                result.Add(connection);
            }
        }

        return result;
    }

    // «Sincronizar ahora»: la conexión del tenant por su id y, con su dominio, la ruta. La ruta tiene que apuntar a esta misma
    // conexión del mismo tenant: si la tienda se reenlazó a otro lado, esta conexión ya no recibe nada y no se sincroniza.
    public async Task<ShopifyConnectionRef?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var connection = await repository.FindAsync(tenantId, connectionId, cancellationToken);
        if (connection is null
            || connection.TenantId != tenantId
            || !string.Equals(connection.ProviderKey, Provider, StringComparison.Ordinal)
            || connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopDomain)?.Trim().ToLowerInvariant() is not { Length: > 0 } domain)
        {
            return null;
        }

        return await routes.FindAsync(Provider, domain, cancellationToken) is { } route
            && route.TenantId == tenantId
            && route.ConnectionId == connectionId
                ? await ToRefAsync(route, domain, cancellationToken)
                : null;
    }

    private async Task<ShopifyConnectionRef?> ToRefAsync(ConnectionRoute route, string? shopDomain, CancellationToken cancellationToken)
    {
        var connection = await repository.FindAsync(route.TenantId, route.ConnectionId, cancellationToken);
        if (connection is null)
        {
            // La ruta se borra en cascada con la conexión; una sin conexión es la carrera con ese borrado.
            return null;
        }

        var domain = shopDomain
            ?? connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopDomain)?.Trim().ToLowerInvariant()
            ?? string.Empty;
        var shopId = connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopId) ?? string.Empty;
        var token = await OperationalTokenAsync(route, cancellationToken);
        var expired = ShopifyTokenRefresh.IsExpired(connection.Fields.GetValueOrDefault(ShopifyFieldKeys.TokenExpiresAt), clock.UtcNow);
        // D-S4: el enlace crea la conexión (LinkShopifyStore), así que su CreatedAt es el instante del enlace.
        return new ShopifyConnectionRef(route.TenantId, route.ConnectionId, shopId, domain, token is not null, expired ? null : token)
        {
            LinkedAt = connection.CreatedAt,
            // Spec 2026-11-17 §5.1: los scopes que guardó el canje; una tienda instalada antes de read_products no lo tiene.
            Scopes = ShopifyScopes.Parse(connection.Fields.GetValueOrDefault(ShopifyFieldKeys.Scopes)),
            Profile = ToProfile(IntegrationsShopProfile.TryParse(connection.Fields.GetValueOrDefault(ShopifyFieldKeys.ShopProfile))),
        };
    }

    /// <summary>Spec 2026-11-17 (onboarding) §2: el perfil que guardó Integrations, campo por campo en la copia de Shopify (los
    /// dos records se llaman igual a propósito). Un perfil ausente o roto ya llega como <c>null</c> de
    /// <see cref="IntegrationsShopProfile.TryParse"/>.</summary>
    private static ShopifyShopProfile? ToProfile(IntegrationsShopProfile? profile) =>
        profile is null
            ? null
            : new ShopifyShopProfile(
                profile.Email,
                profile.ContactEmail,
                profile.CurrencyCode,
                profile.TaxesIncluded,
                profile.BillingAddress is not { } address
                    ? null
                    : new ShopifyShopAddress(
                        address.Company,
                        address.Address1,
                        address.Address2,
                        address.City,
                        address.Province,
                        address.ProvinceCode,
                        address.CountryCode,
                        address.Phone));

    // Operativa = conexión Active, módulo shopify efectivo en el tenant (§5.2) y un token que descifra. El módulo se revisa acá
    // aunque ResolveAsync ya mire la visibilidad del proveedor: es la regla de Shopify, no un detalle de Integrations.
    // Spec 2026-12-09 §2.6 (Q1): tampoco es operativa la de una empresa con la eliminación pedida, así el envío de pedidos, la
    // importación de productos y la conciliación no la toman. Sin caché, como toda la guarda.
    private async Task<string?> OperationalTokenAsync(ConnectionRoute route, CancellationToken cancellationToken)
    {
        if (route.Status != ConnectionStatus.Active
            || await tenantModules.FindAsync(route.TenantId, cancellationToken) is not { } modules
            || !modules.IsEnabled(TenantModuleKeys.Shopify)
            || await deletionState.IsDeletionRequestedAsync(route.TenantId, cancellationToken))
        {
            return null;
        }

        var resolved = (await connections.ResolveAsync(route.TenantId, route.ConnectionId, cancellationToken)).Connection;
        return resolved is not null
            && string.Equals(resolved.ProviderKey, Provider, StringComparison.Ordinal)
            && resolved.Secrets.TryGetValue(ShopifyFieldKeys.AccessToken, out var token)
            && !string.IsNullOrWhiteSpace(token)
                ? token
                : null;
    }
}
