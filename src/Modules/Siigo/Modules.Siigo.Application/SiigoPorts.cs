using Modules.Siigo.Domain;

namespace Modules.Siigo.Application;

// Spec 2026-11-18 §5.1: los puertos de Siigo hacia los demás módulos. Siigo sólo ve Tenancy y Audit; conexión, empresa, impuestos,
// catálogo, pedido y cliente entran por estos puertos y su adaptador vive en src/Bootstrapper/Siigo*.cs (SiigoLayerTests). Este archivo
// guarda los de la configuración (Tarea 6); los de productos, pedido y cliente llegan con sus tareas.

/// <summary>Una conexión de Siigo del tenant, con su estado en Integrations (<c>Active</c>, <c>Paused</c>, <c>NeedsAttention</c>).</summary>
public sealed record SiigoConnectionInfo(Guid Id, string Name, string Status);

/// <summary>
/// El resultado de resolver una conexión: sus credenciales ya descifradas, o por qué no se puede usar (<c>not_found</c> también para la
/// conexión de otro proveedor, <c>paused</c>, <c>needs_attention</c>, <c>provider_hidden</c>, <c>provider_disabled</c>,
/// <c>secret_unreadable</c>, <c>incomplete</c>). <see cref="Credentials"/> no es <c>null</c> sólo si <see cref="UnavailableReason"/> lo es.
/// </summary>
public sealed record SiigoConnectionResolution(SiigoCredentials? Credentials, string? UnavailableReason);

/// <summary>Las conexiones de Siigo de Integrations. El adaptador usa <c>IIntegrationConnections</c> (como <c>AiProviderCredentials</c>);
/// Siigo no referencia Integrations.</summary>
public interface ISiigoConnectionDirectory
{
    /// <summary>La conexión de Siigo <b>del tenant</b>, en cualquier estado; <c>null</c> si no existe, es de otro tenant o es de otro
    /// proveedor (el llamador responde 403, nunca 404).</summary>
    Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Las credenciales para <b>emitir</b> (preparar, mandar, reenviar): sólo una conexión <c>Active</c>.</summary>
    Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Las credenciales para <b>configurar</b> (listas del asistente, productos y sus vínculos) o hablar de una factura <b>ya
    /// emitida</b> (PDF, envío a la DIAN, consulta): también una <c>Paused</c>. Nunca para emitir u operar algo nuevo. Pausar es dejar de
    /// facturar, no dejar de configurar ni perder lo emitido.</summary>
    Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Todas las del tenant, por nombre.</summary>
    Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>La empresa de QEP que factura con la conexión.</summary>
public sealed record SiigoCompanyRef(Guid Id, string Name, bool IsActive);

/// <summary>Una cuenta de cobro de la empresa. <paramref name="Key"/> es <see cref="BankAccountKey.Normalize"/> de banco y número.</summary>
public sealed record SiigoBillingAccountRef(string BankName, string AccountNumber, string Key);

/// <summary>Companies. Lee la misma fuente de la que <c>QuotationBillingAccount</c> toma su foto (las cuentas de la empresa).</summary>
public interface ISiigoCompanyDirectory
{
    Task<SiigoCompanyRef?> FindCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SiigoBillingAccountRef>> ListBillingAccountsAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

/// <summary>Una retención del catálogo de impuestos que la empresa tiene asignada.</summary>
public sealed record SiigoWithholdingRef(Guid TaxRateId, string Name, string Type, decimal Percentage);

/// <summary>Catalog y Companies. Las tasas que el paso «Impuestos y retenciones» ofrece vincular.</summary>
/// <summary>Un miembro del tenant que puede ser asesor de un pedido. <paramref name="Active"/> es false para una membresía que ya no está
/// activa pero conserva su vínculo de vendedor.</summary>
public sealed record SiigoMemberRef(Guid MembershipId, string? DisplayName, string? Email, bool Active);

/// <summary>
/// Spec 2026-11-20 (vendedores vinculados) §4.1: los miembros que el paso «Vendedores» ofrece. Todas las membresías activas del tenant,
/// sin filtro de rol (el asesor de un pedido puede ser cualquier miembro), más las de <c>alsoInclude</c> (las que ya tienen vínculo)
/// aunque no estén activas. Nunca una de otro tenant. El adaptador vive en Bootstrapper: Siigo no lee Tenancy ni Identity.
/// </summary>
public interface ISiigoMemberDirectory
{
    Task<IReadOnlyList<SiigoMemberRef>> ListAsync(Guid tenantId, IReadOnlyCollection<Guid> alsoInclude, CancellationToken cancellationToken);
}

public interface ISiigoTaxRateDirectory
{
    /// <summary>Los porcentajes de IVA (enteros) de las tasas que usan los productos activos del tenant. Incluye siempre el 0.</summary>
    Task<IReadOnlyList<int>> ListVatPercentagesInUseAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Las retenciones activas que la empresa tiene asignadas, por nombre y porcentaje.</summary>
    Task<IReadOnlyList<SiigoWithholdingRef>> ListWithholdingRatesAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

/// <summary>El repositorio de la configuración de Siigo. Con tracking: el llamador modifica y guarda con <see cref="ISiigoUnitOfWork"/>.
/// Todo filtra por <c>tenant_id</c>.</summary>
public interface ISiigoSettingsRepository
{
    /// <summary>
    /// La configuración de la conexión; si el módulo todavía no la tiene, la crea vacía con <c>INSERT … ON CONFLICT DO NOTHING</c> (dos
    /// primeros accesos a la vez no chocan: ninguno falla y los dos leen la misma fila). <c>null</c> sólo si la fila existe con otro
    /// tenant. Trae los vínculos de impuestos, retenciones y cuentas; los de productos sólo con <paramref name="withVariantLinks"/>.
    /// </summary>
    Task<SiigoSettings?> FindOrCreateAsync(Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken);

    /// <summary>Como <see cref="FindOrCreateAsync"/>, pero sin crear: <c>null</c> si la conexión todavía no tiene fila (o es de otro
    /// tenant). Para quien sólo necesita saber qué hay guardado.</summary>
    Task<SiigoSettings?> FindAsync(Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken);

    /// <summary>
    /// La configuración de la conexión que factura con esa empresa (<c>IX_settings_tenant_company</c>: una por tenant), o <c>null</c> si
    /// ninguna la eligió. Trae los vínculos de impuestos, retenciones y cuentas, y los de productos <b>sólo de
    /// <paramref name="variantIds"/></b>: la factura los necesita de las líneas del pedido y la tabla llega a miles de filas. Es de lectura:
    /// la factura no modifica la configuración.
    /// </summary>
    Task<SiigoSettings?> FindByCompanyAsync(
        Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>
    /// Como <see cref="FindByCompanyAsync"/> pero por la conexión, con las mismas inclusiones y sólo lectura. Es lo que la factura carga
    /// una vez que Facturación electrónica dijo con qué conexión factura la empresa (spec 2026-12-15 §2): la fuente de esa elección ya
    /// no es <c>siigo.settings.company_id</c>. <c>null</c> si la conexión no tiene configuración (o es de otro tenant).
    /// </summary>
    Task<SiigoSettings?> FindByConnectionForInvoiceAsync(
        Guid tenantId, Guid connectionId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);

    /// <summary>Marks the row for deletion on the next save; its links go with it (cascade). Only for settings whose connection no longer
    /// exists: <c>siigo.settings</c> has no FK to Integrations, so deleting a connection leaves its row behind.</summary>
    void Remove(SiigoSettings settings);

    /// <summary>Vuelve a leer los valores de la fila que ya está rastreada. Para quien la modificó otro contexto, dentro de una transacción
    /// ajena (el espejo de la empresa, <c>SiigoCompanyMirror</c>), y arma la respuesta con lo que quedó guardado. Los vínculos no cambian.</summary>
    Task ReloadAsync(SiigoSettings settings, CancellationToken cancellationToken);
}

/// <summary>Cómo terminó asignar una empresa a una conexión de Siigo.</summary>
public enum SiigoCompanyAssignmentOutcome
{
    Assigned,

    /// <summary>La empresa ya factura con otra conexión que existe: 409 <c>siigo.settings.company_taken</c>.</summary>
    CompanyTaken,
}

/// <summary>
/// Spec 2026-12-15 §2: la asignación de la empresa que factura con cada conexión ya no vive en Siigo sino en Facturación electrónica
/// (<c>Invoicing</c>), que Siigo no ve (<c>SiigoLayerTests</c>). Este puerto la lee y la escribe; el adaptador de Bootstrapper reenvía a
/// <c>InvoicingAssignments</c>. Lo usan la ruta vieja <c>PUT …/company</c> y la emisión de facturas.
/// </summary>
public interface ISiigoCompanyAssignments
{
    /// <summary>La conexión de Siigo con la que factura la empresa, o <c>null</c> si no factura o factura con otro proveedor.</summary>
    Task<Guid?> FindConnectionOfCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);

    /// <summary>
    /// Que la conexión facture para la empresa, con la semántica de la ruta vieja: si la empresa ya factura con otra conexión que existe,
    /// <see cref="SiigoCompanyAssignmentOutcome.CompanyTaken"/>; si la conexión facturaba para otra empresa, esa queda sin proveedor. Con
    /// facturas abiertas en la conexión, 409 <c>invoicing.assignment.open_invoices</c>. Escribe la asignación y el espejo de Siigo en una
    /// sola transacción. <paramref name="actorId"/> es quien firma el cambio, para las auditorías.
    /// <paramref name="expectedSettingsVersion"/> es la versión de la configuración de la conexión que quien llama comparó (el
    /// <c>If-Match</c>): el espejo la compara otra vez contra lo que relee dentro de la transacción, y si la configuración cambió en
    /// medio responde 412 <c>concurrency.conflict</c> y no queda nada escrito.
    /// </summary>
    Task<SiigoCompanyAssignmentOutcome> AssignAsync(
        Guid tenantId, Guid actorId, Guid connectionId, Guid companyId, long expectedSettingsVersion, CancellationToken cancellationToken);
}

/// <summary>Una variante de QEP tal como la tabla de vínculos la pinta: <paramref name="DisplayName"/> es el producto más los valores de
/// sus opciones; <paramref name="IsActive"/> exige variante y producto activos.</summary>
public sealed record SiigoVariantRef(Guid VariantId, string DisplayName, string Code, bool IsActive);

/// <summary>Catalog. Las variantes del tenant para el paso «Productos» (spec 2026-11-18 §5.3). El adaptador lee el catálogo directo
/// (proyección sobre <c>catalog.product_variants</c>, sin cargar el agregado: un producto llega a 2.048 variantes).</summary>
public interface ISiigoVariantCatalog
{
    /// <summary>
    /// Una página de variantes (activas o no), por producto y código. <paramref name="search"/> busca sin distinguir mayúsculas en el
    /// código de la variante y el nombre del producto. <paramref name="onlyVariantIds"/> deja sólo esas (vacía no devuelve filas);
    /// <paramref name="excludeVariantIds"/> las quita: así «vinculadas» y «sin vincular» salen sin cruzar dos esquemas. El total es el de
    /// la búsqueda, no el de la página.
    /// </summary>
    Task<SiigoPage<SiigoVariantRef>> SearchAsync(
        Guid tenantId,
        string? search,
        IReadOnlyCollection<Guid>? onlyVariantIds,
        IReadOnlyCollection<Guid>? excludeVariantIds,
        int skip,
        int take,
        CancellationToken cancellationToken);

    /// <summary>Las variantes activas del tenant (variante y producto activos), para la cobertura. Con <paramref name="onlyVariantIds"/>,
    /// cuántas de ésas lo son.</summary>
    Task<int> CountActiveAsync(Guid tenantId, IReadOnlyCollection<Guid>? onlyVariantIds, CancellationToken cancellationToken);

    /// <summary>Todas las variantes activas con su código, para «Vincular por código». El <c>DisplayName</c> es el del producto: ahí no
    /// se pinta, y armar el de cada variante costaría las opciones de todo el catálogo.</summary>
    Task<IReadOnlyList<SiigoVariantRef>> ListAllActiveCodesAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>El número de un pedido y el nombre de su cliente, como los muestra <c>/orders</c>.</summary>
public sealed record SiigoOrderLabel(string OrderNumber, string? CustomerName);

/// <summary>Geography. Anota en la bandeja del operador una ciudad del exterior que no se pudo vincular (spec 2026-11-26). Escribe y
/// puede fallar: quien llama no deja que eso tumbe la facturación. Lo llaman sólo la vista previa y la emisión; la disponibilidad no lo
/// recibe.</summary>
public interface ISiigoForeignCityInbox
{
    Task ReportAsync(Guid tenantId, Guid orderId, Invoicing.SiigoUnlinkedCity city, CancellationToken cancellationToken);
}

/// <summary>
/// Quotations. El pedido tal como el armador de la factura lo necesita (spec 2026-11-18 §5.5). La marca de «facturado» y las filas de las
/// facturas son de Facturación electrónica. El adaptador (<c>SiigoOrderSource</c>, Bootstrapper) llena <see cref="Invoicing.SiigoInvoiceInput"/> desde el
/// contrato <c>IExternalOrderInvoicing</c> de Quotations y traduce los enums de documento y de persona por nombre; Siigo nunca referencia
/// tipos de Quotations.
/// </summary>
public interface ISiigoOrderSource
{
    /// <summary>La foto del pedido, o <c>null</c> si no es del tenant. Lanza los mismos 422 que la marca manual cuando el pedido no se
    /// puede facturar (anulado, ya facturado, sin pagar, sin datos del cliente).</summary>
    Task<Invoicing.SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);
}

/// <summary>
/// Proyectos y Cotizaciones. El cobro de un proyecto como el armador lo necesita (spec 2026-12-23, tarjeta 676): el adaptador
/// (<c>SiigoProjectChargeSource</c>, Bootstrapper) lo entrega con la forma de un pedido, con sus observaciones ya hechas.
/// </summary>
public interface ISiigoProjectChargeSource
{
    /// <summary>403 sin el permiso de cobros y 404 sin el proyecto o el cobro los lanza Proyectos.</summary>
    Task<Invoicing.SiigoInvoiceInput> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken);
}

/// <summary>
/// Facturación electrónica vista desde las rutas viejas de Siigo (spec 2026-12-15): las facturas y las tandas son de Invoicing, y las
/// rutas <c>/orders/{orderId}/siigo-invoice…</c> y <c>/siigo/invoice-batches…</c> responden lo mismo que siempre. El adaptador
/// (<c>SiigoInvoicingGateway</c>, Bootstrapper) despacha los casos de uso de Invoicing, traduce sus respuestas a los DTO de Siigo y sus
/// errores a los códigos <c>siigo.*</c>. Recibe y devuelve sólo tipos de Siigo: Siigo no referencia Invoicing (<c>SiigoLayerTests</c>).
/// </summary>
public interface ISiigoInvoicing
{
    Task<IReadOnlyList<Invoicing.SiigoInvoiceDto>> ListAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoiceDto> StampAsync(Guid tenantId, Guid orderId, string? kind, CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoiceDto> ResolveAsync(
        Guid tenantId, Guid orderId, string? kind, string? outcome, string? number, CancellationToken cancellationToken);

    Task<IReadOnlyList<Invoicing.SiigoInvoiceDto>> ConfirmAnnulmentAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoicePdfDto> GetPdfAsync(Guid tenantId, Guid orderId, Guid invoiceId, CancellationToken cancellationToken);

    Task SendWhatsAppAsync(Guid tenantId, Guid orderId, Guid invoiceId, CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoiceBatchDto> CreateBatchAsync(
        Guid tenantId,
        IReadOnlyList<Guid> orderIds,
        IReadOnlyList<Invoicing.SiigoPaymentChoice>? payments,
        CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoiceBatchDto> GetBatchAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken);

    Task<Invoicing.SiigoInvoiceBatchPageDto> ListBatchesAsync(
        Guid tenantId, string? page, string? pageSize, CancellationToken cancellationToken);

    /// <summary>La tanda sin terminar que tiene a ese pedido, o <c>null</c>.</summary>
    Task<Guid?> FindQueuedBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>Las llamadas a Siigo que fallaron, que guarda Facturación electrónica: sólo las de Siigo, con los filtros de
    /// <paramref name="filter"/>.</summary>
    Task<CallFailures.SiigoCallFailurePageDto> ListCallFailuresAsync(
        Guid tenantId, CallFailures.SiigoCallFailureFilter filter, CancellationToken cancellationToken);

    /// <summary>La falla de Siigo con ese id; la de otro Proveedor de facturación es 404 como si no existiera.</summary>
    Task<CallFailures.SiigoCallFailureDetailDto> GetCallFailureAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
}
