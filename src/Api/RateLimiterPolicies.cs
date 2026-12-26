namespace Api;

public static class RateLimiterPolicies
{
    // Compartido por las superficies públicas/sin autenticar: ventana fija por IP, generosa
    // para tráfico real pero acotada contra el abuso.
    public const string Public = "public";

    /// <summary>Spec 2026-10-09 §6.7: concurrencia con cola para los webhooks (Meta, Instagram, Shopify), no una
    /// ventana por IP (§8.2). Spec 2026-12-11: una partición por proveedor (patrón de ruta), con los mismos
    /// límites cada una.</summary>
    public const string Webhook = "webhook";

    /// <summary>Endpoints de credenciales (login, registro, reset, aceptar invitación): 10 por minuto
    /// por IP y por endpoint, cada uno con su contador.</summary>
    public const string Credentials = "credentials";

    /// <summary>Lotes de tiempos del navegador: 600 por minuto por IP. Ver su registro en <c>Program.cs</c>.</summary>
    public const string Telemetry = "telemetry";
    /// <summary>Spec 2026-10-30 §6.1: la API externa, ventana fija por IP antes de autenticar
    /// (<c>ApiAccess:RateLimit:PerIpPerMinute</c>). Se particiona por IP y nunca por el header: una partición por clave
    /// inventada sería memoria gratis para quien ataca.</summary>
    public const string External = "external";

    /// <summary>Tienda pública, lecturas y carrito: 300 por minuto por IP del visitante (la que declara el storefront con su clave).</summary>
    public const string StorefrontRead = "storefront-read";

    /// <summary>Tienda pública, envío de solicitudes: 5 cada 10 minutos por IP del visitante.</summary>
    public const string StorefrontSubmit = "storefront-submit";

    /// <summary>Tienda pública, credenciales de compradores: 10 por minuto, por ruta y por IP del visitante.</summary>
    public const string StorefrontCredentials = "storefront-credentials";

    /// <summary>Formulario público de Soporte, configuración y geografía: 60 por minuto por IP del visitante (plan F6).</summary>
    public const string SupportPublicRead = "support-public-read";

    /// <summary>Formulario público de Soporte, radicar y reenviar el PIN: 5 cada 10 minutos por IP del visitante (plan F6).</summary>
    public const string SupportPublicSubmit = "support-public-submit";

    /// <summary>Formulario público de Soporte, consultar un ticket: 10 por minuto por IP del visitante (plan F6).</summary>
    public const string SupportPublicLookup = "support-public-lookup";

    /// <summary>Formulario público de Soporte, abrir y completar la subida de un adjunto: 20 cada 10 minutos por IP del visitante
    /// (plan F33). Cinco adjuntos por radicado, cada uno con dos llamadas, más los reintentos.</summary>
    public const string SupportPublicUpload = "support-public-upload";

    /// <summary>Página pública de las cotizaciones de proyecto, consultar: 30 por minuto por IP del visitante (spec 2026-12-15 de envío).</summary>
    public const string ProjectPublicLookup = "project-public-lookup";

    /// <summary>Página pública de las cotizaciones de proyecto, responder: 10 por minuto por IP del visitante, compartidos entre aprobar,
    /// pedir cambios y rechazar (spec 2026-12-15 de envío y spec 792).</summary>
    public const string ProjectPublicApprove = "project-public-approve";

    /// <summary>Página pública de las cotizaciones de proyecto, vista previa del total: 60 por minuto por IP del visitante (tarjeta 529).
    /// Va aparte de consultar: la página la llama en cada casilla que el cliente marca o desmarca.</summary>
    public const string ProjectPublicPreview = "project-public-preview";

    /// <summary>Página pública de la prefactura, consultar: 30 por minuto por IP del visitante (tarjeta 662).</summary>
    public const string ProjectPreInvoicePublicLookup = "project-pre-invoice-public-lookup";

    /// <summary>Página pública de la prefactura, aceptar y pedir cambios, con un solo cupo: 10 por minuto por IP del visitante (tarjeta 662).</summary>
    public const string ProjectPreInvoicePublicRespond = "project-pre-invoice-public-respond";

    /// <summary>Crear y duplicar cotizaciones de proyecto, con un solo cupo: 120 por minuto por IP (spec 814). Va por IP y no
    /// por usuario porque el limitador corre antes de autenticar; el tope por miembro lo pone el alta
    /// (<c>ProjectQuotationCreationLimit</c>).</summary>
    public const string ProjectQuotationCreate = "project-quotation-create";
}
