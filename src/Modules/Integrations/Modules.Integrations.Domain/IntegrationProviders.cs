using Modules.Tenancy.Domain;

namespace Modules.Integrations.Domain;

public static class ZenviaFieldKeys
{
    public const string ApiToken = "apiToken";
    public const string FromNumber = "fromNumber";
    public const string TemplateId = "templateId";
    public const string OrderTemplateId = "orderTemplateId";
    public const string InvoiceTemplateId = "invoiceTemplateId";
}

/// <summary>Spec 2026-10-09 §6.1. Los dos primeros son de sólo lectura para la pantalla; los demás son
/// internos (los escribe el handler de Embedded Signup o el probador). <see cref="RegistrationPin"/> es el
/// PIN de verificación en dos pasos con el que se registró el número: Meta exige el vigente en cada
/// <c>/register</c>, así que sin guardarlo no hay re-registro posible.</summary>
public static class WhatsAppCloudFieldKeys
{
    public const string DisplayPhoneNumber = "displayPhoneNumber";
    public const string VerifiedName = "verifiedName";
    public const string PhoneNumberId = "phoneNumberId";
    public const string WabaId = "wabaId";
    public const string QualityRating = "qualityRating";
    public const string AccessToken = "accessToken";
    public const string RegistrationPin = "registrationPin";
}

/// <summary>Spec 2026-10-14 §6.1. <see cref="Username"/> y <see cref="AccountName"/> son de sólo lectura para la
/// pantalla (los refresca el probador); <see cref="IgUserId"/>, <see cref="TokenExpiresAt"/> y
/// <see cref="AccessToken"/> son internos: los escribe el handler de Instagram Login y el worker de refresco.
/// <see cref="TokenExpiresAt"/> viaja en ISO 8601 (<c>O</c>, UTC): el worker lo lee para saber cuándo refrescar.</summary>
public static class InstagramFieldKeys
{
    public const string Username = "username";
    public const string AccountName = "accountName";
    public const string IgUserId = "igUserId";
    public const string TokenExpiresAt = "tokenExpiresAt";
    public const string AccessToken = "accessToken";
}

/// <summary>Spec 2026-10-15 §4.1. <see cref="ShopDomain"/> y <see cref="ShopName"/> son de sólo lectura para la pantalla
/// (los escribe el enlace y el probador refresca el nombre); <see cref="ShopId"/>, <see cref="Scopes"/>,
/// <see cref="WebhookSubscriptionIds"/> y <see cref="AccessToken"/> son internos. <see cref="Scopes"/> y
/// <see cref="WebhookSubscriptionIds"/> viajan separados por coma; los ids de las suscripciones los escribe y los repone
/// Integrations (enlace y probador, D-S19). Spec 2026-11-12: el token offline expira; <see cref="RefreshToken"/> es el
/// secreto con el que el worker lo renueva, y <see cref="TokenExpiresAt"/> y <see cref="RefreshTokenExpiresAt"/> viajan en
/// ISO 8601 (<c>O</c>, UTC), con el formato de <see cref="ShopifyTokenRefresh.Format"/>. Los tres son internos.</summary>
public static class ShopifyFieldKeys
{
    public const string ShopDomain = "shopDomain";
    public const string ShopName = "shopName";
    public const string ShopId = "shopId";
    public const string Scopes = "scopes";
    public const string WebhookSubscriptionIds = "webhookSubscriptionIds";
    public const string TokenExpiresAt = "tokenExpiresAt";
    public const string RefreshTokenExpiresAt = "refreshTokenExpiresAt";
    public const string AccessToken = "accessToken";
    public const string RefreshToken = "refreshToken";

    /// <summary>Spec 2026-11-17 §2 (plan D1): el perfil de la tienda (correo, moneda, dirección de facturación…) como JSON
    /// compacto. Interno: lleva datos personales del comerciante y no sale en la respuesta de la conexión. Lo escriben el
    /// enlace y el probador; lo lee el asistente de configuración del módulo <c>shopify</c>.</summary>
    public const string ShopProfile = "shopProfile";
}

/// <summary>Spec 2026-10-21 D-H1. Todos son campos que escribe una persona; <see cref="ApiKey"/> es el único secreto.
/// <see cref="AuthHeader"/> y <see cref="TestPath"/> son opcionales: sin ellos el consumidor usa <c>x-api-key</c> y <c>/</c>.</summary>
public static class ExternalApiFieldKeys
{
    public const string BaseUrl = "baseUrl";
    public const string AuthHeader = "authHeader";
    public const string ApiKey = "apiKey";
    public const string TestPath = "testPath";
}

/// <summary>Plan 2026-11-12, C-1: la clave de la cuenta de Anthropic del tenant, el único campo.</summary>
public static class AnthropicFieldKeys
{
    public const string ApiKey = "apiKey";
}

/// <summary>Spec 2026-10-29 §4.5: la clave de la cuenta de OpenAI del tenant, el único campo.</summary>
public static class OpenAiFieldKeys
{
    public const string ApiKey = "apiKey";
}

/// <summary>Spec 2026-11-18 (integración Siigo). <see cref="Username"/> (el usuario API de Siigo) y <see cref="AccessKey"/> (el
/// secreto) los escribe una persona; <see cref="AccountName"/> es de sólo lectura para la pantalla y lo escribe el probador cuando la
/// API de Siigo lo da.</summary>
public static class SiigoFieldKeys
{
    public const string Username = "username";
    public const string AccessKey = "accessKey";
    public const string AccountName = "accountName";
}

/// <summary>Spec 2026-11-21 (integración Coordinadora) §5.1. Dos juegos de credenciales que da Coordinadora al cliente: el del AGS
/// (<see cref="ApiKey"/> y <see cref="ApiPassword"/>, el <c>apikey</c> y la <c>clave</c> del cotizador) y el del servidor de guías
/// (<see cref="ClientId"/>, <see cref="GuidesUser"/> y <see cref="GuidesPassword"/>: <c>id_cliente</c>, <c>usuario</c> y la contraseña,
/// que viaja como su SHA-256). <see cref="Nit"/> es el NIT del cliente ante Coordinadora, sin dígito de verificación. Todos los escribe
/// una persona.</summary>
public static class CoordinadoraFieldKeys
{
    public const string Nit = "nit";
    public const string ApiKey = "apiKey";
    public const string ApiPassword = "apiPassword";
    public const string ClientId = "clientId";
    public const string GuidesUser = "guidesUser";
    public const string GuidesPassword = "guidesPassword";
}

/// <summary>
/// La lista cerrada de proveedores, como <see cref="TenantModuleKeys.All"/> (spec 2026-10-08,
/// «Catálogo»). Cada proveedor entra con el spec de su consumidor, porque sin módulo consumidor nunca
/// sería visible (decisión 4): Zenvia con <c>quotations</c>, WhatsApp Business (Meta) con
/// <c>messaging</c> (spec 2026-10-09), Shopify con <c>shopify</c> (spec 2026-10-15).
/// </summary>
public static class IntegrationProviders
{
    /// <summary>D1: tope de conexiones por tenant y proveedor.</summary>
    public const int DefaultMaxConnections = 20;

    // El id de una plantilla de Zenvia es un UUID (`d0e79149-ed61-4784-9883-d86807f46ce5`).
    private const string ZenviaTemplateIdPattern =
        @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z";

    /// <summary>ASCII visible sin espacios, el patrón de los tokens de Zenvia y de la clave de Siigo.</summary>
    private const string PrintableWithoutSpaces = @"^[\x21-\x7E]+\z";

    private const string ZenviaTemplateIdMessage =
        "Copia el ID de la plantilla tal como aparece en Zenvia (formato xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx).";

    /// <summary>
    /// La cuenta de Zenvia, el número emisor y sus plantillas. Las plantillas sí son campos de la conexión
    /// (spec 2026-10-21 D11, que revisa la D6 del 2026-10-08): en Zenvia una plantilla va atada al número que
    /// la envía. La de pedido es opcional: sin ella el pedido responde <c>order.whatsapp.not_configured</c>.
    /// Los patrones de token y número son los de <c>UpdateWhatsAppSettingsValidator</c> de <c>6612298</c>:
    /// token en ASCII visible y número E.164 sin «+».
    /// </summary>
    public static readonly IntegrationProvider Zenvia = new(
        "zenvia",
        "Zenvia (WhatsApp)",
        IntegrationCategory.Messaging,
        // Cotizaciones y pedidos (la plantilla de pedido es un campo de la conexión): un tenant que oculta uno de los dos
        // sigue configurándolo.
        [TenantModuleKeys.Quotations, TenantModuleKeys.Orders],
        [
            new FieldDefinition(
                ZenviaFieldKeys.ApiToken,
                "API token",
                FieldKind.Secret,
                required: true,
                maxLength: 512,
                pattern: @"^[\x21-\x7E]+\z",
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla de Zenvia."),
            new FieldDefinition(
                ZenviaFieldKeys.FromNumber,
                "Número emisor",
                FieldKind.Phone,
                required: true,
                maxLength: 15,
                pattern: @"^[0-9]{10,15}\z",
                invalidMessage: "Escribe el número con indicativo de país, sólo dígitos y sin '+' (entre 10 y 15)."),
            new FieldDefinition(
                ZenviaFieldKeys.TemplateId,
                "ID de la plantilla de cotización",
                FieldKind.Text,
                required: true,
                maxLength: 36,
                pattern: ZenviaTemplateIdPattern,
                invalidMessage: ZenviaTemplateIdMessage),
            new FieldDefinition(
                ZenviaFieldKeys.OrderTemplateId,
                "ID de la plantilla de pedido",
                FieldKind.Text,
                required: false,
                maxLength: 36,
                pattern: ZenviaTemplateIdPattern,
                invalidMessage: ZenviaTemplateIdMessage),
            new FieldDefinition(
                ZenviaFieldKeys.InvoiceTemplateId,
                "ID de la plantilla de factura",
                FieldKind.Text,
                required: false,
                maxLength: 36,
                pattern: ZenviaTemplateIdPattern,
                invalidMessage: ZenviaTemplateIdMessage),
        ],
        DefaultMaxConnections,
        // Plan 2026-10-21: el operador habilita Zenvia por tenant; tener quotations no alcanza.
        requiresTenantEnablement: true);

    /// <summary>Spec 2026-10-09 §6.1: WhatsApp Business (Meta). Lo consume <c>messaging</c>; tope 5 por
    /// tenant. <c>displayPhoneNumber</c> no lleva el patrón E.164 de Zenvia: Meta lo devuelve formateado
    /// («+57 300 123 4567») y se guarda tal cual. El <c>accessToken</c> es un secreto interno: nunca lo
    /// escribe una persona.</summary>
    public static readonly IntegrationProvider WhatsAppCloud = new(
        "whatsapp-cloud",
        "WhatsApp Business (Meta)",
        IntegrationCategory.Messaging,
        [TenantModuleKeys.Messaging],
        [
            new FieldDefinition(
                WhatsAppCloudFieldKeys.DisplayPhoneNumber, "Número", FieldKind.Phone,
                required: false, maxLength: 32, pattern: null,
                invalidMessage: "El número que devolvió Meta no tiene una forma válida."),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.VerifiedName, "Nombre verificado", FieldKind.Text,
                required: false, maxLength: 512, pattern: null,
                invalidMessage: "El nombre verificado que devolvió Meta no tiene una forma válida."),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.PhoneNumberId, "Id del número en Meta", FieldKind.Text,
                required: false, maxLength: 32, pattern: @"^[0-9]{1,32}\z",
                invalidMessage: "El id del número tiene que ser numérico.", isInternal: true),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.WabaId, "Id de la cuenta de WhatsApp Business", FieldKind.Text,
                required: false, maxLength: 32, pattern: @"^[0-9]{1,32}\z",
                invalidMessage: "El id de la cuenta tiene que ser numérico.", isInternal: true),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.QualityRating, "Calidad del número", FieldKind.Text,
                required: false, maxLength: 16, pattern: null,
                invalidMessage: "La calidad que devolvió Meta no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.AccessToken, "Token de acceso", FieldKind.Secret,
                required: false, maxLength: 2048, pattern: null,
                invalidMessage: "El token que devolvió Meta no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                WhatsAppCloudFieldKeys.RegistrationPin, "PIN de verificación en dos pasos", FieldKind.Secret,
                required: false, maxLength: 6, pattern: @"^[0-9]{6}\z",
                invalidMessage: "El PIN tiene que ser de seis dígitos.", isInternal: true),
        ],
        maxConnections: 5,
        onboarding: ProviderOnboarding.MetaEmbeddedSignup);

    /// <summary>Spec 2026-10-14 §6.1: Instagram (Meta), con Instagram Login. Lo consume <c>messaging</c>; tope 5 por
    /// tenant, como <see cref="WhatsAppCloud"/>. El id de la cuenta es numérico (el IGSID del negocio); el token es
    /// un secreto interno que nunca escribe una persona.</summary>
    public static readonly IntegrationProvider Instagram = new(
        "instagram",
        "Instagram (Meta)",
        IntegrationCategory.Messaging,
        [TenantModuleKeys.Messaging],
        [
            new FieldDefinition(
                InstagramFieldKeys.Username, "Usuario", FieldKind.Text,
                required: false, maxLength: 64, pattern: null,
                invalidMessage: "El usuario que devolvió Meta no tiene una forma válida."),
            new FieldDefinition(
                InstagramFieldKeys.AccountName, "Nombre de la cuenta", FieldKind.Text,
                required: false, maxLength: 256, pattern: null,
                invalidMessage: "El nombre que devolvió Meta no tiene una forma válida."),
            new FieldDefinition(
                InstagramFieldKeys.IgUserId, "Id de la cuenta en Meta", FieldKind.Text,
                required: false, maxLength: 64, pattern: @"^[0-9]{1,64}\z",
                invalidMessage: "El id de la cuenta tiene que ser numérico.", isInternal: true),
            new FieldDefinition(
                InstagramFieldKeys.TokenExpiresAt, "Vencimiento del token", FieldKind.Text,
                required: false, maxLength: 40, pattern: null,
                invalidMessage: "El vencimiento del token no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                InstagramFieldKeys.AccessToken, "Token de acceso", FieldKind.Secret,
                required: false, maxLength: 2048, pattern: null,
                invalidMessage: "El token que devolvió Meta no tiene una forma válida.", isInternal: true),
        ],
        maxConnections: 5,
        onboarding: ProviderOnboarding.InstagramLogin);

    /// <summary>Spec 2026-10-15 §4.1: una tienda Shopify, conectada por OAuth. Lo consume el módulo <c>shopify</c>; tope
    /// <see cref="DefaultMaxConnections"/> por tenant. El dominio es el <c>*.myshopify.com</c> que devuelve Shopify y es la
    /// clave de la ruta del webhook. El token offline de la Admin API es un secreto interno que nunca escribe una
    /// persona.</summary>
    public static readonly IntegrationProvider Shopify = new(
        "shopify",
        "Shopify",
        IntegrationCategory.Commerce,
        [TenantModuleKeys.Shopify],
        [
            new FieldDefinition(
                // El tope es el de la ruta: el dominio es su external_id, y uno más largo no se podría enrutar.
                ShopifyFieldKeys.ShopDomain, "Dominio de la tienda", FieldKind.Text,
                required: false, maxLength: IntegrationConnectionRoute.ExternalIdMaxLength, pattern: null,
                invalidMessage: "El dominio que devolvió Shopify no tiene una forma válida."),
            new FieldDefinition(
                ShopifyFieldKeys.ShopName, "Nombre de la tienda", FieldKind.Text,
                required: false, maxLength: 255, pattern: null,
                invalidMessage: "El nombre que devolvió Shopify no tiene una forma válida."),
            new FieldDefinition(
                ShopifyFieldKeys.ShopId, "Id de la tienda en Shopify", FieldKind.Text,
                required: false, maxLength: 64, pattern: @"^[0-9]{1,64}\z",
                invalidMessage: "El id de la tienda tiene que ser numérico.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.Scopes, "Permisos concedidos", FieldKind.Text,
                required: false, maxLength: 1024, pattern: null,
                invalidMessage: "Los permisos que devolvió Shopify no tienen una forma válida.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.WebhookSubscriptionIds, "Suscripciones de webhooks", FieldKind.Text,
                required: false, maxLength: 2048, pattern: null,
                invalidMessage: "Las suscripciones que devolvió Shopify no tienen una forma válida.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.TokenExpiresAt, "Vencimiento del token", FieldKind.Text,
                required: false, maxLength: 40, pattern: null,
                invalidMessage: "El vencimiento del token no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.RefreshTokenExpiresAt, "Vencimiento del token de refresco", FieldKind.Text,
                required: false, maxLength: 40, pattern: null,
                invalidMessage: "El vencimiento del token de refresco no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.AccessToken, "Token de acceso", FieldKind.Secret,
                required: false, maxLength: 2048, pattern: null,
                invalidMessage: "El token que devolvió Shopify no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                ShopifyFieldKeys.RefreshToken, "Token de refresco", FieldKind.Secret,
                required: false, maxLength: 2048, pattern: null,
                invalidMessage: "El token de refresco que devolvió Shopify no tiene una forma válida.", isInternal: true),
            new FieldDefinition(
                // 4096 es ShopifyShopProfile.FieldMaxLength (Integrations.Application, que el dominio no ve): cámbialos juntos.
                ShopifyFieldKeys.ShopProfile, "Perfil de la tienda", FieldKind.Text,
                required: false, maxLength: 4096, pattern: null,
                invalidMessage: "El perfil que devolvió Shopify no tiene una forma válida.", isInternal: true, isPrivate: true),
        ],
        DefaultMaxConnections,
        onboarding: ProviderOnboarding.ShopifyOAuth);

    /// <summary>Spec 2026-10-21 D-H1: una API externa del tenant, que consume el bloque HTTP de <c>automations</c>. Sin
    /// habilitación por tenant: tener el módulo alcanza. El patrón de <c>baseUrl</c> sólo exige https sin query ni
    /// fragmento; que el host no sea una IP ni un rango privado (D-H2) lo revisa el probador y cada llamada, no el
    /// catálogo.</summary>
    public static readonly IntegrationProvider ExternalApi = new(
        "external-api",
        "API externa",
        IntegrationCategory.Automation,
        [TenantModuleKeys.Automations],
        [
            new FieldDefinition(
                ExternalApiFieldKeys.BaseUrl, "Dirección base", FieldKind.Url,
                required: true, maxLength: 300, pattern: @"^https://[^\s/?#]+(/[^\s?#]*)?\z",
                invalidMessage: "Escribe la dirección completa con https://, sin query."),
            new FieldDefinition(
                ExternalApiFieldKeys.AuthHeader, "Header de la clave", FieldKind.Text,
                // Fallo P2-R30: ni un header que usa el transporte (Host sería el SNI y mandaría la clave en claro), sin distinguir
                // mayúsculas. La misma lista que ExternalApiUrlPolicy.IsReservedHeader (Infrastructure), amarrada por prueba.
                required: false, maxLength: 64,
                pattern: @"^(?!(?i:host|connection|keep-alive|transfer-encoding|te|trailer|upgrade|cookie|user-agent)\z)(?!(?i:proxy-|content-))[A-Za-z0-9-]{1,64}\z",
                invalidMessage: "El nombre del header sólo puede tener letras, números y guiones, y no puede ser uno reservado como Host o Content-Type."),
            new FieldDefinition(
                ExternalApiFieldKeys.ApiKey, "Clave de la API", FieldKind.Secret,
                required: true, maxLength: 512, pattern: @"^[\x21-\x7E]{1,512}\z",
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla."),
            new FieldDefinition(
                ExternalApiFieldKeys.TestPath, "Ruta de prueba", FieldKind.Text,
                required: false, maxLength: 200, pattern: @"^/[^\s?#]*\z",
                invalidMessage: "Escribe una ruta que empiece por «/», sin espacios ni query."),
        ],
        maxConnections: 10,
        onboarding: ProviderOnboarding.Form,
        requiresTenantEnablement: false);

    /// <summary>Plan 2026-11-12, C-1: la clave de la cuenta de Anthropic del tenant (BYOK, owner 2026-11-12), que consumen los agentes
    /// IA y el copiloto (spec 2026-11-17, D-C2). Una por tenant y sin habilitación por tenant: todo tenant con <c>ai</c> o <c>copilot</c> puede conectarla (P-16). El patrón sólo exige texto
    /// imprimible sin espacios: el formato de las claves es de Anthropic y lo juzga el probador, no el catálogo. La pantalla ve los
    /// últimos 4 caracteres (D-A23).</summary>
    public static readonly IntegrationProvider Anthropic = new(
        "anthropic",
        "Anthropic (Claude)",
        IntegrationCategory.Ai,
        [TenantModuleKeys.Ai, TenantModuleKeys.Copilot],
        [
            new FieldDefinition(
                AnthropicFieldKeys.ApiKey, "Clave de API", FieldKind.Secret,
                required: true, maxLength: 256, pattern: @"^[\x21-\x7E]{1,256}\z",
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla.",
                revealSuffix: 4),
        ],
        maxConnections: 1,
        onboarding: ProviderOnboarding.Form,
        requiresTenantEnablement: false);

    /// <summary>Spec 2026-10-29 §4.5 y plan 2026-11-12, C-1: la clave de la cuenta de OpenAI del tenant (BYOK), con la misma forma que la
    /// de Anthropic. Llega con su adaptador (Tarea 6): un proveedor que nadie puede usar no se ofrece. Lo prueba <c>GET /v1/models</c>
    /// (spec §9.1, O-10).</summary>
    public static readonly IntegrationProvider OpenAi = new(
        "openai",
        "OpenAI",
        IntegrationCategory.Ai,
        [TenantModuleKeys.Ai, TenantModuleKeys.Copilot],
        [
            new FieldDefinition(
                OpenAiFieldKeys.ApiKey, "Clave de API", FieldKind.Secret,
                required: true, maxLength: 256, pattern: @"^[\x21-\x7E]{1,256}\z",
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla.",
                revealSuffix: 4),
        ],
        maxConnections: 1,
        onboarding: ProviderOnboarding.Form,
        requiresTenantEnablement: false);

    /// <summary>Spec 2026-11-18 (integración Siigo): la cuenta de Siigo Nube del tenant, que consume el módulo <c>invoicing</c> para emitir la
    /// factura electrónica de un pedido. Sin habilitación por tenant: tener el módulo alcanza. El patrón de la clave sólo exige texto
    /// imprimible sin espacios: el formato es de Siigo y lo juzga el probador. La pantalla ve los últimos 4 caracteres.</summary>
    public static readonly IntegrationProvider Siigo = new(
        "siigo",
        "Siigo",
        IntegrationCategory.Accounting,
        [TenantModuleKeys.Invoicing],
        [
            new FieldDefinition(
                SiigoFieldKeys.Username, "Usuario API", FieldKind.Text,
                required: true, maxLength: 256, pattern: null,
                invalidMessage: "Escribe el usuario API de Siigo tal como aparece en tu cuenta."),
            new FieldDefinition(
                SiigoFieldKeys.AccessKey, "Clave de acceso", FieldKind.Secret,
                required: true, maxLength: 512, pattern: @"^[\x21-\x7E]{1,512}\z",
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla de Siigo.",
                revealSuffix: 4),
            new FieldDefinition(
                SiigoFieldKeys.AccountName, "Nombre de la cuenta", FieldKind.Text,
                required: false, maxLength: 256, pattern: null,
                invalidMessage: "El nombre que devolvió Siigo no tiene una forma válida."),
        ],
        DefaultMaxConnections,
        onboarding: ProviderOnboarding.Form,
        requiresTenantEnablement: false);

    /// <summary>Spec 2026-11-21 (integración Coordinadora) §5.1: la cuenta de Coordinadora del tenant, que consume el módulo
    /// <c>coordinadora</c> para cotizar y generar guías desde el pedido. Estrena la categoría <see cref="IntegrationCategory.Shipping"/>.
    /// Sin habilitación por tenant: tener el módulo alcanza. Las claves sólo exigen texto imprimible sin espacios (el formato es de
    /// Coordinadora y lo juzgan sus servidores); el NIT va sólo con dígitos, sin puntos ni dígito de verificación, que es como lo
    /// recibe el cotizador.</summary>
    public static readonly IntegrationProvider Coordinadora = new(
        "coordinadora",
        "Coordinadora",
        IntegrationCategory.Shipping,
        [TenantModuleKeys.Coordinadora],
        [
            new FieldDefinition(
                CoordinadoraFieldKeys.Nit, "NIT", FieldKind.Text,
                required: true, maxLength: 15, pattern: @"^[0-9]{5,15}\z",
                invalidMessage: "Escribe el NIT sólo con dígitos, sin puntos ni dígito de verificación."),
            new FieldDefinition(
                CoordinadoraFieldKeys.ApiKey, "API key (cotizador)", FieldKind.Secret,
                required: true, maxLength: 256, pattern: PrintableWithoutSpaces,
                invalidMessage: "La API key sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla de Coordinadora."),
            new FieldDefinition(
                CoordinadoraFieldKeys.ApiPassword, "Clave (cotizador)", FieldKind.Secret,
                required: true, maxLength: 256, pattern: PrintableWithoutSpaces,
                invalidMessage: "La clave sólo puede tener letras, números y símbolos, sin espacios: vuelve a copiarla de Coordinadora."),
            new FieldDefinition(
                CoordinadoraFieldKeys.ClientId, "Id de cliente (guías)", FieldKind.Text,
                required: true, maxLength: 32, pattern: @"^[0-9A-Za-z_-]{1,32}\z",
                invalidMessage: "El id de cliente de guías sólo lleva letras, números, guion y guion bajo."),
            new FieldDefinition(
                CoordinadoraFieldKeys.GuidesUser, "Usuario (guías)", FieldKind.Text,
                required: true, maxLength: 128, pattern: PrintableWithoutSpaces,
                invalidMessage: "Escribe el usuario de guías tal como te lo dio Coordinadora, sin espacios."),
            new FieldDefinition(
                CoordinadoraFieldKeys.GuidesPassword, "Contraseña (guías)", FieldKind.Secret,
                required: true, maxLength: 256, pattern: PrintableWithoutSpaces,
                invalidMessage: "La contraseña de guías sólo puede tener letras, números y símbolos, sin espacios."),
        ],
        // Una cuenta de Coordinadora por tenant (spec §5.1): el módulo elige «la conexión del tenant» sin preguntar cuál.
        maxConnections: 1,
        onboarding: ProviderOnboarding.Form,
        requiresTenantEnablement: false);

    public static readonly IReadOnlyList<IntegrationProvider> All = [Zenvia, WhatsAppCloud, Instagram, Shopify, ExternalApi, Anthropic, OpenAi, Siigo, Coordinadora];

    /// <summary>Ordinal, como el <c>CHECK</c>: <c>"Zenvia"</c> no es <c>"zenvia"</c>.</summary>
    public static IntegrationProvider? Find(string? key) =>
        key is null
            ? null
            : All.FirstOrDefault(provider => string.Equals(provider.Key, key, StringComparison.Ordinal));

    /// <summary>Como <c>TenantModuleKey.Parse</c>: lanza con una clave desconocida.</summary>
    public static IntegrationProvider Parse(string key) =>
        Find(key) ?? throw new ArgumentException($"'{key}' is not a known integration provider key.", nameof(key));
}
