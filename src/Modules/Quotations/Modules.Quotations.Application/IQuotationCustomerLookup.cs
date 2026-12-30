namespace Modules.Quotations.Application;

/// <summary>
/// Puerto hacia el módulo Customers (US-1/US-18: no se cotiza a un cliente sin CUC o inactivo).
///
/// Declarado acá y no como <c>ProjectReference</c> directo a
/// <c>Modules.Customers.Application</c>: ningún módulo de negocio referencia a otro directamente
/// (mismo criterio que <c>IProductImageLookup</c> en Catalog y <c>ICustomerGeographyLookup</c> en
/// Customers, CAT-05). El adaptador se implementa en <c>Bootstrapper</c>, que ya referencia a los
/// dos módulos y cuyo trabajo es exactamente cablearlos.
/// </summary>
public interface IQuotationCustomerLookup
{
    Task<QuotationCustomerRef?> FindAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Ids de cliente cuyo numero de identificacion (NIT/CC/...) contiene <paramref name="term"/>
    /// — lo usa el filtro de cotizaciones por NIT (ListQuotations.cs): resuelve el texto libre a
    /// ids antes de filtrar <c>Quotation.ClientId</c>, porque la cotizacion no guarda el NIT.
    /// Sin paginar, mismo criterio que <c>FindExistingIdentificationsAsync</c> en Customers.
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByIdentificationAsync(
        Guid tenantId, string term, CancellationToken cancellationToken);

    /// <summary>
    /// Lo mismo que <see cref="SearchIdsByIdentificationAsync"/> pero contra el CUC — lo usa el
    /// filtro del listado de pedidos (ListOrders.cs). Son dos metodos y no uno con un campo a
    /// elegir porque son dos filtros distintos de la pantalla: el CUC es el codigo que emite el
    /// sistema y el NIT es el documento que trae el cliente, y buscar "900" en el equivocado
    /// devuelve otra cosa.
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByCucAsync(
        Guid tenantId, string term, CancellationToken cancellationToken);

    /// <summary>
    /// Los ids de los clientes del tenant cuyo nombre contiene <paramref name="term"/>, sin distinguir mayúsculas y sin comodines,
    /// para que la lista de cotizaciones de proyecto también busque por cliente. Sin tope: uno dejaría fuera cotizaciones sin avisar.
    /// Vacío si el término queda en blanco. A diferencia de las búsquedas por NIT y por CUC, no suma el cliente que quedó de una
    /// fusión: la fila muestra el nombre del que quedó, así que buscar el nombre viejo no debe traerla.
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByNameAsync(Guid tenantId, string term, CancellationToken cancellationToken);

    /// <summary>
    /// Los ids de los clientes del tenant cuyo nombre o razón social contiene <paramref name="term"/>, sin distinguir mayúsculas ni
    /// tildes y sin comodines, para el filtro por nombre del listado y el Excel de pedidos (spec 934). Sin tope: uno dejaría fuera
    /// pedidos sin avisar. Vacío si el término queda en blanco. No suma el cliente que quedó de una fusión: la fila muestra el nombre
    /// del que quedó, así que buscar el nombre viejo no debe traerla.
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(Guid tenantId, string term, CancellationToken cancellationToken);

    /// <summary>
    /// El nombre de cada uno de estos clientes, en una sola consulta batch — lo usa el listado
    /// (ListQuotations.cs) para que cada fila viaje con el nombre del cliente ya resuelto. Sin
    /// esto, quien pinta la tabla tiene que pedir un cliente por fila: N+1 contra Customers por
    /// cada página del listado.
    ///
    /// Devuelve <c>QuotationCustomerRef</c> no, sólo el nombre: el listado no necesita CUC,
    /// teléfono ni el perfil de impuestos, y traerlos sería exponer datos del cliente que esa
    /// pantalla no muestra. Un id sin match simplemente no aparece en el resultado.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> clientIds, CancellationToken cancellationToken);

    /// <summary>
    /// La ficha completa de cada uno de estos clientes, en una sola consulta batch — la usa el
    /// Excel de pedidos para resolver ciudad/dirección/teléfono/correo cuando la entrega de un
    /// pedido "son los mismos datos del cliente" (el caso normal, ver <see cref="QuotationParty"/>),
    /// que sin esto sería una consulta por fila. Un id sin match simplemente no aparece en el
    /// resultado, mismo criterio que <see cref="FindNamesAsync"/>.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, QuotationCustomerRef>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> clientIds, CancellationToken cancellationToken);

    /// <summary>
    /// El contacto <paramref name="contactId"/> de la empresa <paramref name="clientId"/> (spec 2026-11-10 §4.6): null salvo
    /// que sea un cliente del tenant, sin fusionar, cuya empresa sea <paramref name="clientId"/>. Un contacto de otra
    /// empresa, de otro tenant, fusionado o el propio cliente dan null: quien llama no distingue entre ellos.
    /// </summary>
    Task<QuotationClientContact?> FindContactAsync(
        Guid tenantId, Guid clientId, Guid contactId, CancellationToken cancellationToken);

    /// <summary>
    /// Los contactos sin fusionar de <paramref name="clientId"/>, por nombre, hasta 100 (para el diálogo de envío). Vacío si el
    /// cliente no tiene o si él mismo es un contacto.
    /// </summary>
    Task<IReadOnlyList<QuotationClientContact>> ListContactsAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken);
}

/// <summary>Un contacto de la empresa de un documento: lo que el envío por WhatsApp necesita (a quién y a qué número).</summary>
public sealed record QuotationClientContact(Guid Id, string Name, string? Phone);

// Name/Phone/Address se agregaron para el envío por WhatsApp (SendQuotation.cs): son los
// mismos tres campos que ya resuelve el frontend para armar el `wa.me` — se traen acá para
// que el backend pueda mandar la plantilla de Zenvia sin una segunda ida y vuelta al módulo
// Customers. Phone/Address quedan nullable porque lo son en el agregado `Customer` — el
// llamador decide qué hacer si faltan (SendQuotation.cs lo trata como "no se puede enviar").
// VatSurplus es el excedente de IVA que la cotizacion copia al crearse (Quotation.CustomerVatSurplus) y que un borrador
// sigue actualizando (spec 901):
// igual criterio que Name/Phone/Address arriba, un pass-through desde Customer. WithRetention ya no es un
// dato del cliente: el adaptador lo deriva de sus tasas asignadas (alguna Retefuente) y sólo lo lee la
// respuesta (client.withRetention, para el frontend viejo). Ningún cálculo lo usa: las retenciones salen de las
// tasas congeladas en el documento.
// Cuc es nulo en un cliente incompleto (spec 2026-10-10 §6.2); QuotationCustomerEligibility lo rechaza.
public sealed record QuotationCustomerRef(
    Guid Id,
    Guid TenantId,
    string? Cuc,
    bool IsActive,
    string Name,
    string? Phone,
    string? Address,
    bool WithRetention,
    bool VatSurplus,
    // Lo que sigue no lo usa ninguna regla del modulo: es lo que la pantalla de la cotizacion
    // muestra del cliente. Viaja aca para que el detalle no tenga que pedir la ficha completa a
    // Customers en una segunda consulta.
    string? Email = null,
    Guid? CityId = null,
    string? CityName = null,
    Guid? DepartmentId = null,
    string? DepartmentName = null,
    IReadOnlyCollection<QuotationCustomerAddressRef>? Addresses = null,
    DateTimeOffset? UpdatedAt = null,
    /// <summary>La razon social, cuando el cliente es una empresa. La cotizacion puede facturar
    /// a este nombre en vez de al de contacto — ver <c>Quotation.BillingUsesBusinessName</c>.
    /// </summary>
    string? BusinessName = null,
    /// <summary>El número del documento de identidad del cliente (NIT, CC...), sin el tipo. Lo usa
    /// la columna "Documento de identidad" del Excel de pedidos (ajuste 2026-09-26), que el ERP
    /// del tenant importa en vez del CUC. Null cuando quien arma la referencia no lo trae.
    /// </summary>
    string? IdentificationNumber = null,
    /// <summary>Spec 2026-10-10 §6.3: a un incompleto no se le cotiza ni se le vende. Default <c>true</c> para que
    /// los dobles de prueba viejos sigan describiendo un cliente cotizable.</summary>
    bool IsComplete = true,
    /// <summary>Natural o jurídica de la ficha ("Natural" | "Juridica"), tal como viaja al contrato. Spec 2026-10-26.</summary>
    string? PersonType = null,
    /// <summary>País del cliente (ISO alfa-2). Con él se decide a qué país se factura: el del cliente, o el del tenant si no lo tiene.</summary>
    string? Country = null,
    /// <summary>Tipo del documento de la ficha (uno de los diez códigos: NIT, CC, CE, PASAPORTE, NIF, NIE, TAX_ID, CED_FIS, DIMEX, CED_JUR), el tipo de <see cref="IdentificationNumber"/>.</summary>
    string? IdentificationType = null,
    /// <summary>The region of a foreign customer (provincia guardada, spec 2026-11-23); null when it has none.</summary>
    QuotationRegionDto? Region = null,
    /// <summary>La libreta de perfiles de facturación (spec 2026-11-24), la principal primero. Sólo la trae
    /// <see cref="IQuotationCustomerLookup.FindAsync"/> (el detalle); <c>FindManyAsync</c> (el Excel) la deja vacía.</summary>
    IReadOnlyList<QuotationCustomerBillingProfileRef>? BillingProfiles = null,
    /// <summary>Cuántos perfiles admite un cliente; lo dice Customers.</summary>
    int BillingProfileLimit = 0)
{
    /// <summary>El correo al que sale lo que se le envía al cliente, o <c>null</c> si la ficha no tiene o sólo trae espacios. Una sola
    /// regla para el envío de la cotización de proyecto y para el detalle que avisa de su falta.</summary>
    public string? DeliveryEmail => string.IsNullOrWhiteSpace(Email) ? null : Email;
}

/// <summary>Un perfil de facturación de la ficha del cliente, resuelto, para que la cotización y el pedido lo copien en su
/// facturación. Ningún documento guarda su id.</summary>
public sealed record QuotationCustomerBillingProfileRef(
    Guid Id,
    string Name,
    string? PersonType,
    string IdentificationType,
    string IdentificationNumber,
    string? Phone,
    string? Email,
    string Address,
    string Country,
    Guid? CityId,
    string? CityName,
    Guid? DepartmentId,
    string? DepartmentName,
    QuotationRegionDto? Region,
    IReadOnlyList<QuotationClientWithholdingRateResponse> WithholdingTaxRates,
    bool VatSurplus,
    bool IsPrincipal);

/// <summary>Una direccion de la libreta del cliente, para el selector de envio de la
/// cotizacion.</summary>
public sealed record QuotationCustomerAddressRef(
    Guid Id,
    string Name,
    string Address,
    string? Phone,
    Guid? CityId,
    string? CityName,
    Guid? DepartmentId,
    string? DepartmentName,
    bool IsPrincipal,
    /// <summary>ISO alfa-2. Fuera de Colombia <see cref="CityId"/> y <see cref="DepartmentId"/> son null y la ciudad
    /// es el texto de <see cref="CityName"/>.</summary>
    string Country = "CO",
    /// <summary>The region of a foreign address; null when it has none.</summary>
    QuotationRegionDto? Region = null);
