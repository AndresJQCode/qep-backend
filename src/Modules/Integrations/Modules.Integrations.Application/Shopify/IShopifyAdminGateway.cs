namespace Modules.Integrations.Application.Shopify;

/// <summary>
/// Spec 2026-10-15 §4.3 (canje y enlace) y §4.1 (probador) contra Shopify. El adaptador vive en Infrastructure sobre el
/// cliente nombrado <c>integrations.shopify-admin</c>. A diferencia de <see cref="IWhatsAppSignupGateway"/>, una falla del
/// proveedor <b>lanza</b> <see cref="ShopifyGatewayException"/> con su clase; el handler la traduce a su código. Nunca
/// registra el <c>code</c>, el token ni el client secret.
/// </summary>
public interface IShopifyAdminGateway
{
    /// <summary><c>POST https://{shop}/admin/oauth/access_token { client_id, client_secret, code, expiring: "1" }</c> → token
    /// offline que expira, con su refresh token (spec 2026-11-12 §6.1). Una respuesta sin <c>refresh_token</c>,
    /// <c>expires_in</c> o <c>refresh_token_expires_in</c> es <see cref="ShopifyGatewayFailure.Invalid"/>.</summary>
    Task<ShopifyTokenGrant> ExchangeCodeAsync(string shop, string code, CancellationToken cancellationToken);

    /// <summary>El refresco (spec 2026-11-12 §5): el mismo endpoint, como formulario, con <c>grant_type=refresh_token</c>.
    /// Shopify rota los dos tokens. Un 4xx (salvo 429) es <see cref="ShopifyGatewayFailure.Rejected"/>: el refresh token ya
    /// no sirve y sólo lo arregla volver a abrir la app.</summary>
    Task<ShopifyTokenGrant> RefreshTokenAsync(string shop, string refreshToken, CancellationToken cancellationToken);

    /// <summary><c>{ shop { id name myshopifyDomain … billingAddress { … } } }</c> por GraphQL, con
    /// <c>X-Shopify-Access-Token</c>. Trae también el perfil de la tienda (spec 2026-11-17 §2): un campo del perfil ausente
    /// o de otro tipo es <c>null</c>, nunca <see cref="ShopifyGatewayFailure.Invalid"/>; sólo el <c>id</c> lo es.</summary>
    Task<ShopifyShopInfo> GetShopAsync(string shop, string accessToken, CancellationToken cancellationToken);

    /// <summary>Las suscripciones de la app en esa tienda (<c>webhookSubscriptions</c>), para no duplicar un topic.</summary>
    Task<IReadOnlyList<ShopifyWebhookSubscription>> ListWebhooksAsync(string shop, string token, CancellationToken cancellationToken);

    /// <summary><c>webhookSubscriptionCreate</c> con formato JSON; los <c>userErrors</c> son <see cref="ShopifyGatewayFailure.Rejected"/>.</summary>
    Task<ShopifyWebhookSubscription> CreateWebhookAsync(
        string shop, string token, string topic, Uri callback, CancellationToken cancellationToken);

    /// <summary>Spec 2026-12-10 §2.2: la mutation <c>appUninstall</c>, que desinstala sólo la app que llama (y Shopify borra sus
    /// webhooks). Irreversible para esa instalación. Los <c>userErrors</c> son <see cref="ShopifyGatewayFailure.Rejected"/>.</summary>
    Task UninstallAppAsync(string shop, string accessToken, CancellationToken cancellationToken);
}

/// <param name="Scopes">Los scopes concedidos, separados por coma, tal como los devuelve Shopify. Vacío si el refresco no
/// los repite (D13).</param>
/// <param name="ExpiresIn">Lo que vive el token de acceso (1 hora). Duración y no fecha: el gateway no tiene reloj, y la
/// fecha la calcula quien guarda con su <c>IClock</c> (D6).</param>
/// <param name="RefreshTokenExpiresIn">Lo que vive el refresh token (90 días).</param>
public sealed record ShopifyTokenGrant(
    string AccessToken, string Scopes, string RefreshToken, TimeSpan ExpiresIn, TimeSpan RefreshTokenExpiresIn)
{
    // El ToString de un record imprime los tokens en cualquier log o mensaje que lo interpole.
    public override string ToString() => $"ShopifyTokenGrant {{ Scopes = {Scopes}, ExpiresIn = {ExpiresIn} }}";
}

/// <param name="Id">El id numérico de la tienda (el final de <c>gid://shopify/Shop/{id}</c>), como lo traen los webhooks.</param>
/// <param name="Profile">Spec 2026-11-17 §2: el perfil de la tienda; <c>null</c> si Shopify no devolvió ninguno de sus
/// campos. Lleva correo y teléfono: no va a logs.</param>
public sealed record ShopifyShopInfo(string Id, string Name, string Domain, ShopifyShopProfile? Profile = null);

/// <param name="Topic">El enum de GraphQL (<c>ORDERS_CREATE</c>), no el de REST (<c>orders/create</c>).</param>
public sealed record ShopifyWebhookSubscription(string Id, string Topic, Uri? CallbackUrl);

/// <summary>Las tres clases de falla que el handler distingue: Shopify dijo que no (4xx, <c>userErrors</c>), no se pudo
/// hablar con Shopify (red, timeout, 429, 5xx) o respondió algo que no se puede usar (cuerpo ilegible, valor que no
/// cabe en su columna).</summary>
public enum ShopifyGatewayFailure
{
    Rejected,
    Unreachable,
    Invalid,
}

/// <summary>Sin el cuerpo de la respuesta ni nada de lo enviado: Shopify puede repetir el <c>code</c> en un error.</summary>
public sealed class ShopifyGatewayException : Exception
{
    public ShopifyGatewayException(ShopifyGatewayFailure kind, int? status)
        : base($"Shopify call failed: {kind} (HTTP {status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}).")
    {
        Kind = kind;
        Status = status;
    }

    public ShopifyGatewayFailure Kind { get; }

    /// <summary>El status HTTP; <c>null</c> si no hubo respuesta (red o timeout).</summary>
    public int? Status { get; }
}
