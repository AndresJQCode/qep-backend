namespace Modules.Customers.Application;

/// <summary>
/// La ciudad de un cliente, resuelta. Tipo propio de <c>Customers</c> y no el <c>CityDto</c> de
/// <c>Modules.Geography.Application</c> aunque el shape coincida: este modulo no puede referenciar
/// ese ensamblado (ver <see cref="ICustomerGeographyLookup"/>), asi que reusarlo no es una opcion.
/// </summary>
public sealed record CustomerCityDto(Guid Id, string DivipolaCode, string Name);

/// <summary>La contraparte de <see cref="CustomerCityDto"/> para el departamento.</summary>
public sealed record CustomerDepartmentDto(Guid Id, string DivipolaCode, string Name);


/// <summary>Una direccion del cliente. `Address` es la calle; `Name` es a quien pertenece
/// ("Bodega Norte"). El departamento no viaja: es el de la ciudad, y el frontend ya lo resuelve
/// contra `geography` para filtrar el combobox.</summary>
/// <summary>
/// La region (provincia) guardada de un domicilio de afuera de Colombia, ya resuelta: la ficha la preselecciona sin pedirle
/// nada mas a Geography. <c>null</c> para Colombia (su departamento sale de la ciudad) y para lo que no tiene region guardada.
/// </summary>
public sealed record CustomerRegionDto(Guid Id, string Name);

public sealed record CustomerAddressDto(
    Guid Id,
    string Name,
    string Address,
    string? Phone,
    /// <summary>Null en una dirección de afuera de Colombia: no tiene ciudad DIVIPOLA.</summary>
    Guid? CityId,
    string CityName,
    /// <summary>El departamento **no** se guarda —es el de la ciudad— pero sí viaja: el
    /// formulario lo necesita para filtrar el combobox de ciudad al editar la dirección. Null (y
    /// <c>DepartmentName</c> null) en una dirección de afuera.</summary>
    Guid? DepartmentId,
    string? DepartmentName,
    bool IsPrincipal,
    /// <summary>ISO-3166-1 alfa-2. Toda dirección anterior al campo es <c>CO</c>.</summary>
    string Country = "CO",
    /// <summary>La region guardada de una direccion de afuera; <c>null</c> en Colombia o sin region.</summary>
    CustomerRegionDto? Region = null,
    /// <summary>La region (provincia) escrita a mano de una direccion de un pais sin catalogo de regiones; <c>null</c> si no hay.
    /// Excluyente con <c>Region</c> (BFF: la pantalla pinta <c>Region?.Name ?? RegionName</c>).</summary>
    string? RegionName = null);

public sealed record CustomerAddressRequest(
    string Name,
    string Address,
    Guid? CityId,
    string? Phone,
    bool IsPrincipal,
    /// <summary>Opcional: sin país la dirección es colombiana, como antes del campo. El mismo cuerpo
    /// sirve al POST y al PUT de una dirección.</summary>
    string? Country = null,
    /// <summary>La ciudad escrita a mano de una dirección de afuera; en <c>CO</c> va <c>CityId</c>.</summary>
    string? CityName = null,
    /// <summary>La region (provincia) de una direccion de afuera con catalogo de regiones; en <c>CO</c> se rechaza. Ausente
    /// la borra: el PUT reemplaza.</summary>
    Guid? RegionId = null,
    /// <summary>La region escrita a mano de una direccion de un pais **sin** catalogo de regiones (max. 120, recortada, vacia es
    /// <c>null</c>); excluyente con <c>RegionId</c> (422 <c>customers.region.ambiguous</c>) y rechazada con <c>CO</c> o un pais
    /// con catalogo (422, clave <c>RegionName</c>). Ausente la borra: el PUT reemplaza.</summary>
    string? RegionName = null);

public sealed record CustomerDto(
    Guid Id,
    string? Cuc,
    /// <summary>El nombre de la persona de contacto.</summary>
    string Name,
    /// <summary>La razon social, cuando el cliente es una empresa. Null si no lo es.</summary>
    string? BusinessName,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    /// <summary>La calle del **domicilio del cliente**; su ciudad va en <c>City</c>. Se conserva
    /// plano —y no solo dentro de `Addresses`— porque es lo que la cotizacion y el PDF muestran
    /// como domicilio. Las direcciones de envio van en `Addresses`, y marcar otra como principal
    /// no cambia este campo (spec 2026-09-18).</summary>
    string? Address,
    /// <summary>El pais del cliente, ISO-3166-1 alpha-2 (<c>CO</c>, <c>ES</c>). Decide cual de los
    /// dos carriles de ciudad viene lleno.</summary>
    string? Country,
    /// <summary>La ciudad DIVIPOLA resuelta. **Null cuando el cliente no es de Colombia**: su
    /// ciudad viaja en <c>CityName</c>.</summary>
    CustomerCityDto? City,
    /// <summary>El departamento DIVIPOLA resuelto. Null por lo mismo que <c>City</c>.</summary>
    CustomerDepartmentDto? Department,
    /// <summary>La ciudad escrita a mano de un cliente de afuera. Null para uno colombiano, que
    /// usa <c>City</c>. Quien pinta la ficha usa <c>City?.Name ?? CityName</c>.</summary>
    string? CityName,
    ClientClassificationDto? Classification,
    IReadOnlyCollection<CustomerAddressDto> Addresses,
    bool WithRetention,
    bool VatSurplus,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    /// <summary>Spec 2026-10-10 §5.2: con <c>false</c>, CUC, documento, correo, dirección, país, ciudad y clasificación pueden venir en <c>null</c>.</summary>
    bool IsComplete,
    /// <summary>Spec 2026-10-11 §4.2: las etiquetas del cliente, por nombre. Viaja siempre, vacía si no tiene.</summary>
    IReadOnlyCollection<TagDto> Tags,
    /// <summary>Spec 2026-10-11 decisión 10. Viaja siempre; con <c>optedOut = false</c> sus otros campos son null.</summary>
    MarketingConsentDto MarketingConsent,
    /// <summary>Spec 2026-10-14 decisión 10: el <c>@usuario</c> de Instagram de un cliente que escribió por ese canal; null si no.</summary>
    string? InstagramUsername = null,
    /// <summary>Spec 2026-10-24 §3.3: con un valor, la ficha es de un cliente fusionado. Sólo <c>GetCustomerHandler</c> lo llena;
    /// los demás handlers devuelven <c>null</c> porque un fusionado no se escribe.</summary>
    CustomerMergedIntoDto? MergedInto = null,
    /// <summary>Spec 2026-10-26: <c>"Natural"</c> o <c>"Juridica"</c>; <c>null</c> es «sin tipo».</summary>
    string? PersonType = null,
    /// <summary>Spec 2026-11-10: la empresa de la que este cliente es contacto; <c>null</c> si no tiene. Siempre se llena por
    /// <c>CustomerMapping.ToDtoAsync</c>, el camino que comparten todos los handlers que responden la ficha.</summary>
    CustomerCompanyDto? Company = null,
    /// <summary>Spec 2026-11-10 §4.2: cuántos contactos sin fusionar tiene la empresa (0 si no es empresa). Lo llenan el listado y
    /// <c>CustomerMapping.ToDtoAsync</c>.</summary>
    int ContactCount = 0,
    /// <summary>Los contactos de la empresa, hasta <see cref="CustomerContactsLimits.MaxInDetail"/>, por nombre. Sólo lo llena
    /// <c>CustomerMapping.ToDtoAsync</c> (la ficha); el listado no los trae y deja <c>null</c>.</summary>
    IReadOnlyList<CustomerContactDto>? Contacts = null,
    /// <summary>Spec impuestos por tipo §9.2: las tasas de retención asignadas, con lo que la ficha pinta. <c>null</c> se
    /// lee como vacío. <see cref="WithRetention"/> se deriva de ellas.</summary>
    IReadOnlyList<CustomerWithholdingTaxRateDto>? WithholdingTaxRates = null,
    /// <summary>Spec ReteICA por empresa §9.3: los municipios donde el cliente es agente retenedor. <c>null</c> se lee como
    /// vacío; el listado no lo trae.</summary>
    IReadOnlyList<CustomerWithholdingAgentCityDto>? WithholdingAgentCities = null,
    /// <summary>La region (provincia) del domicilio, resuelta. Solo el detalle la llena; el listado y el Excel dejan <c>null</c>.</summary>
    CustomerRegionDto? Region = null,
    /// <summary>Spec 2026-11-24 §3.6: la libreta de perfiles de facturación, la principal primero y el resto por nombre.
    /// <c>null</c> se lee como vacío; el listado y el Excel no los traen.</summary>
    IReadOnlyList<CustomerBillingProfileDto>? BillingProfiles = null,
    /// <summary>La region (provincia) escrita a mano del domicilio de un pais sin catalogo de regiones; <c>null</c> si no hay.
    /// Excluyente con <c>Region</c> (BFF: la ficha pinta <c>Region?.Name ?? RegionName</c>). Sale del agregado, sin Geography.</summary>
    string? RegionName = null,
    /// <summary>La versión del cliente (token de concurrencia). BFF: la pantalla la manda de vuelta en <c>If-Match</c> al guardar
    /// (<c>PUT /customers/{id}</c>) sin pedir otra cosa; sin ella, quien guarda segundo pisa lo del primero. Sube con cada cambio de la ficha.</summary>
    long Version = 0)
{
    /// <summary>Nunca <c>null</c>: un llamador que no conoce el campo recibe la lista vacía.</summary>
    public IReadOnlyList<CustomerWithholdingTaxRateDto> WithholdingTaxRates { get; init; } = WithholdingTaxRates ?? [];

    /// <summary>Nunca <c>null</c>, por lo mismo que <see cref="WithholdingTaxRates"/>.</summary>
    public IReadOnlyList<CustomerWithholdingAgentCityDto> WithholdingAgentCities { get; init; } = WithholdingAgentCities ?? [];

    /// <summary>Nunca <c>null</c>, por lo mismo que <see cref="WithholdingTaxRates"/>.</summary>
    public IReadOnlyList<CustomerBillingProfileDto> BillingProfiles { get; init; } = BillingProfiles ?? [];

    /// <summary>Cuántos perfiles admite un cliente. Viaja para que la pantalla no ofrezca guardar uno más sin escribir el
    /// número en el frontend (BFF).</summary>
    public int BillingProfileLimit { get; init; } = Domain.CustomerBillingProfile.MaxPerCustomer;
}

/// <summary>
/// Un perfil de facturación del cliente como lo pintan la ficha y el documento que lo copia (BFF): ciudad y departamento
/// resueltos también en <c>CO</c>, la región con nombre y las tasas con lo que se muestra, para no pedir nada más.
/// </summary>
public sealed record CustomerBillingProfileDto(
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
    CustomerRegionDto? Region,
    IReadOnlyList<CustomerWithholdingTaxRateDto> WithholdingTaxRates,
    bool VatSurplus,
    bool IsPrincipal,
    /// <summary>La region escrita a mano de un pais sin catalogo de regiones; <c>null</c> si no hay. Excluyente con <c>Region</c>.</summary>
    string? RegionName = null);

/// <summary>
/// El cuerpo de <c>POST</c> y <c>PUT …/billing-profiles</c> (spec 2026-11-24 §3.1). El <c>PUT</c> reemplaza: lo que no
/// venga se borra, salvo <c>IsPrincipal</c> en <c>false</c>, que no desmarca.
/// </summary>
public sealed record CustomerBillingProfileRequest(
    string? Name,
    string? PersonType,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string? Country,
    Guid? CityId,
    string? CityName,
    Guid? RegionId,
    IReadOnlyList<Guid>? WithholdingTaxRateIds,
    bool VatSurplus,
    bool IsPrincipal,
    /// <summary>Como en <see cref="CreateCustomerRequest"/>; el PUT reemplaza, así que ausente la borra.</summary>
    string? RegionName = null);

/// <summary>
/// La referencia de municipio del spec ReteICA por empresa (§9.1): la misma forma en tasas, empresas, clientes y documentos.
/// No reusa <see cref="CustomerCityDto"/>, que trae el código DIVIPOLA y no el departamento.
/// </summary>
public sealed record CustomerMunicipalityDto(Guid Id, string Name, Guid DepartmentId, string DepartmentName);

/// <summary>
/// Un municipio donde el cliente es agente retenedor de un impuesto municipal (spec ReteICA por empresa §9.3), con el
/// municipio resuelto (BFF): la ficha lo pinta sin preguntarle a Geography.
/// </summary>
public sealed record CustomerWithholdingAgentCityDto(string Type, string Country, CustomerMunicipalityDto City);

/// <summary>
/// Un municipio donde el cliente es agente retenedor, como llega en el cuerpo de crear y editar (spec ReteICA por empresa
/// §9.3). <c>Type</c> tiene que ser un tipo municipal de <c>Country</c>.
/// </summary>
public sealed record WithholdingAgentCityRequest(string Type, string Country, Guid CityId);

/// <summary>
/// Una tasa de retención asignada a un cliente, con los datos del catálogo que la ficha necesita para pintarla sin otra
/// llamada (BFF). Desde el spec ReteICA por empresa (A15) sólo son tasas nacionales (<c>"Retefuente"</c>).
/// </summary>
/// <param name="AppliesTo">El nombre de <c>WithholdingScope</c> de la tasa: <c>All</c>, <c>Goods</c> o <c>Services</c> (spec
/// 2026-11-18 servicios pendientes §2). Un cliente puede tener una Retefuente de bienes y otra de servicios, y la ficha
/// dice cuál es cuál con este campo, aunque la tasa ya no esté en el catálogo activo; sin él tendrías que cruzar el id con
/// ese catálogo. Va al final y con default para no tocar las construcciones existentes.</param>
public sealed record CustomerWithholdingTaxRateDto(
    Guid Id,
    string Name,
    string Type,
    string Country,
    decimal Percentage,
    bool IsActive,
    string AppliesTo = nameof(BuildingBlocks.Domain.Taxes.WithholdingScope.All));

/// <summary>Spec 2026-11-10 §4.2: un contacto como lo pinta la ficha de su empresa.</summary>
public sealed record CustomerContactDto(Guid Id, string Name, string? Phone, string? Email, bool IsComplete, bool IsActive);

/// <summary>G12: la ficha de una empresa trae a lo sumo estos contactos; <c>contactCount</c> sigue contando todos.</summary>
public static class CustomerContactsLimits
{
    public const int MaxInDetail = 100;
}

/// <summary>Spec 2026-11-10 §4.1: la empresa de un contacto, ya con su etiqueta (<c>BusinessName ?? Name</c>, A4). Es un objeto
/// y no un id suelto (BFF): la ficha pinta el nombre, el aviso de «incompleta» y «inactiva» sin un segundo <c>GET</c>.</summary>
public sealed record CustomerCompanyDto(Guid Id, string Name, bool IsComplete, bool IsActive);

/// <summary>El cuerpo de <c>PUT /customers/{id}/company</c>: <c>null</c> desvincula.</summary>
public sealed record SetCustomerCompanyRequest(Guid? CompanyId);

/// <summary>
/// A dónde fue un cliente fusionado. Es un objeto y no un id suelto (BFF): la ficha del fusionado muestra «Fusionado con
/// <c>name</c>» y navega a <c>id</c> en un solo paso; con sólo el id, la pantalla tendría que adivinar el destino con un
/// segundo <c>GET</c> o con un 404.
/// </summary>
public sealed record CustomerMergedIntoDto(Guid Id, string Name);

public sealed record CustomerResponse(
    Guid Id,
    string? Cuc,
    string Name,
    string? BusinessName,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string? Country,
    CustomerCityDto? City,
    CustomerDepartmentDto? Department,
    string? CityName,
    ClientClassificationDto? Classification,
    IReadOnlyCollection<CustomerAddressDto> Addresses,
    bool WithRetention,
    bool VatSurplus,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    /// <summary>Spec 2026-10-10 §5.2: con <c>false</c>, CUC, documento, correo, dirección, país, ciudad y clasificación pueden venir en <c>null</c>.</summary>
    bool IsComplete,
    IReadOnlyCollection<TagDto> Tags,
    MarketingConsentDto MarketingConsent,
    /// <summary>Viaja siempre, <c>null</c> incluido (sin <c>JsonIgnore</c>): la pantalla distingue «no está fusionado» de «el campo
    /// no existe». <c>CustomerMergeResponse</c> lo copia; una prueba de paridad amarra que los dos records tengan los mismos campos.</summary>
    CustomerMergedIntoDto? MergedInto = null,
    /// <summary>Spec 2026-10-26: <c>null</c> es «sin tipo» y viaja igual (sin <c>JsonIgnore</c>).</summary>
    string? PersonType = null,
    /// <summary>Spec 2026-11-10: viaja siempre, <c>null</c> incluido (sin <c>JsonIgnore</c>), como <c>MergedInto</c>.</summary>
    CustomerCompanyDto? Company = null,
    /// <summary>Spec 2026-11-10 §4.2: los contactos de la empresa por nombre (hasta 100); <c>[]</c> para quien no tiene.</summary>
    IReadOnlyList<CustomerContactDto>? Contacts = null,
    /// <summary>Todos los contactos sin fusionar, aunque <c>Contacts</c> venga recortada.</summary>
    int ContactCount = 0,
    /// <summary>Spec impuestos por tipo §9.2: viaja siempre, vacía si el cliente no retiene.</summary>
    IReadOnlyList<CustomerWithholdingTaxRateDto>? WithholdingTaxRates = null,
    /// <summary>Spec ReteICA por empresa §9.3: viaja siempre, vacía si el cliente no es agente en ningún municipio.</summary>
    IReadOnlyList<CustomerWithholdingAgentCityDto>? WithholdingAgentCities = null,
    /// <summary>Viaja siempre, <c>null</c> incluido (sin <c>JsonIgnore</c>): sin region guardada la ficha no preselecciona nada.</summary>
    CustomerRegionDto? Region = null,
    /// <summary>Spec 2026-11-24 §3.6: viaja siempre, vacía si el cliente no tiene perfiles.</summary>
    IReadOnlyList<CustomerBillingProfileDto>? BillingProfiles = null,
    /// <summary>La region (provincia) escrita a mano de un pais sin catalogo de regiones: viaja siempre, <c>null</c> incluido.
    /// Excluyente con <c>Region</c>: la ficha pinta <c>Region?.Name ?? RegionName</c>.</summary>
    string? RegionName = null,
    /// <summary>La versión del cliente (token de concurrencia). BFF: la pantalla la manda de vuelta en <c>If-Match</c> al guardar
    /// (<c>PUT /customers/{id}</c>) sin pedir otra cosa; sin ella, quien guarda segundo pisa lo del primero. Sube con cada cambio de la ficha.</summary>
    long Version = 0)
{
    public IReadOnlyList<CustomerWithholdingTaxRateDto> WithholdingTaxRates { get; init; } = WithholdingTaxRates ?? [];

    public IReadOnlyList<CustomerWithholdingAgentCityDto> WithholdingAgentCities { get; init; } = WithholdingAgentCities ?? [];

    public IReadOnlyList<CustomerBillingProfileDto> BillingProfiles { get; init; } = BillingProfiles ?? [];

    /// <summary>El tope de perfiles (BFF): la pantalla no escribe el número, ver <see cref="CustomerDto"/>.</summary>
    public int BillingProfileLimit { get; init; } = Domain.CustomerBillingProfile.MaxPerCustomer;
}

/// <summary>
/// La fila del listado. Es un subconjunto a proposito, igual que en empresas: <c>address</c> no
/// se pinta en la grilla, y mandarla multiplica el cuerpo de la respuesta por cada cliente del
/// tenant sin que nadie la mire.
///
/// <c>Email</c> si viaja (CLI-FILTROS-01, columna "Contacto" junto a <c>Phone</c>) — decision de
/// producto explicita de mostrar PII de contacto en la grilla, a cambio de que el usuario no
/// tenga que abrir el detalle para ver como comunicarse con el cliente.
///
/// <c>City</c>, <c>Department</c> y <c>Classification</c> viajan resueltos. <c>Department</c> se
/// agrego para el filtro multiple de Departamento/Ciudad del listado: sin el, elegir un
/// departamento en el filtro no tiene con que columna mostrarse en la grilla.
/// </summary>
public sealed record CustomerListItemResponse(
    Guid Id,
    string? Cuc,
    string Name,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Country,
    CustomerCityDto? City,
    CustomerDepartmentDto? Department,
    string? CityName,
    ClientClassificationDto? Classification,
    bool IsActive,
    /// <summary>Spec 2026-10-10 §5.2: con <c>false</c>, CUC, documento, correo, dirección, país, ciudad y clasificación pueden venir en <c>null</c>.</summary>
    bool IsComplete,
    /// <summary>Spec 2026-10-24 (B4): «Fusionar con…» propone como el que queda al cliente más viejo, y la pantalla lo elige con
    /// esta fecha sin pedir la ficha de cada candidato.</summary>
    DateTimeOffset CreatedAt,
    /// <summary>Spec 2026-11-10 §4.1: la razón social, para que la grilla distinga a una empresa de una persona sin pedir la ficha.</summary>
    string? BusinessName,
    string? PersonType,
    /// <summary>La empresa de un contacto (<c>null</c> si no lo es), resuelta en lote para toda la página.</summary>
    CustomerCompanyDto? Company,
    /// <summary>Cuántos contactos sin fusionar tiene la fila (0 si no es empresa), contados en lote para toda la página.</summary>
    int ContactCount);

/// <summary>
/// El sobre del listado, con el total que la paginacion necesita.
///
/// Empresas devuelve solo <c>Items</c> porque no pagina; clientes si —el consumidor manda
/// <c>page</c> y <c>pageSize</c>—, y una pagina sin total deja a la UI sin saber cuantas hay.
/// </summary>
public sealed record CustomersResponse(
    IReadOnlyCollection<CustomerListItemResponse> Items,
    int Total,
    int Page,
    int PageSize);

// IsActive no viaja en los requests: un cliente nace activo y solo cambia por /deactivate y
// /activate. Un booleano editable convertiria la inactivacion en un PUT comun y la dejaria sin su
// propia entrada de auditoria, el mismo razonamiento que fijo el contrato de producto en CAT-02b y
// el de empresa en EMP-08.
//
// El CUC tampoco viaja: lo emite el backend al crear. El formulario tiene el campo, pero de solo
// lectura — `CLI-01` lo dice explicito; su prefijo puede cambiar en un Update, pero por el lado
// del servidor, al resolver la clasificacion, nunca porque el cliente lo haya mandado.
//
// ClassificationId es opcional (decision del owner, 2026-10-19): el formulario de alta la ofrece
// primero pero no la exige, y sin ella el CUC no lleva prefijo. Ausente o null es "sin
// clasificacion"; en un PUT eso la quita. CityId era obligatorio hasta que llego el pais: ahora es obligatorio **solo
// para Colombia**, y un cliente de afuera manda CityName en su lugar. Cual de los dos hace falta
// lo decide CustomerWriteRules segun Country, y el dominio lo vuelve a exigir en
// Customer.EnsureValidLocation.
public sealed record CreateCustomerRequest(
    string Name,
    /// <summary>Opcional: solo los clientes que son empresas la tienen. Vacio y ausente son lo
    /// mismo.</summary>
    string? BusinessName,
    string IdentificationType,
    string IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    /// <summary>ISO-3166-1 alpha-2. Obligatorio.</summary>
    string Country,
    /// <summary>La ciudad DIVIPOLA. Obligatoria si <c>Country</c> es <c>CO</c>, ignorada si
    /// no.</summary>
    Guid? CityId,
    /// <summary>La ciudad escrita a mano. Obligatoria si <c>Country</c> **no** es <c>CO</c>,
    /// ignorada si lo es.</summary>
    string? CityName,
    Guid? ClassificationId,
    bool VatSurplus,
    /// <summary>Spec 2026-10-26: <c>"Natural"</c> o <c>"Juridica"</c>. Opcional; en un PUT, ausente lo borra.</summary>
    string? PersonType = null,
    /// <summary>Spec impuestos por tipo §9.2: las tasas de retención del cliente (a lo sumo una por país y tipo). Ausente o
    /// <c>null</c> no toca lo guardado (en el alta, ninguna); una lista vacía las quita.</summary>
    IReadOnlyList<Guid>? WithholdingTaxRateIds = null,
    /// <summary>Heredado: el frontend viejo todavía lo manda. Se ignora; la respuesta lo deriva de las tasas asignadas.</summary>
    bool? WithRetention = null,
    /// <summary>Spec ReteICA por empresa §9.3: los municipios donde el cliente es agente retenedor. Ausente o <c>null</c> no
    /// toca lo guardado (en el alta, ninguno); una lista vacía los quita.</summary>
    IReadOnlyList<WithholdingAgentCityRequest>? WithholdingAgentCities = null,
    /// <summary>Spec 2026-11-15 «Contacto de» en el alta: la empresa de la que el cliente nace como contacto. Ausente o
    /// <c>null</c> lo crea sin empresa. Sólo en el alta: editar no lo toca, el vínculo va por <c>PUT …/company</c>.</summary>
    Guid? CompanyId = null,
    /// <summary>La region (provincia) del domicilio de un pais con catalogo de regiones distinto de Colombia; con <c>CO</c> se
    /// rechaza (422 con la clave <c>RegionId</c>). Ausente la deja en blanco.</summary>
    Guid? RegionId = null,
    /// <summary>Spec 2026-11-27: los perfiles de facturación que nacen con el cliente, con la misma forma que el cuerpo de
    /// <c>POST …/billing-profiles</c>. Existe porque el formulario de alta arma los perfiles como borradores y los manda
    /// con el cliente: así se guardan juntos o no se guarda nada, en vez de dejar un cliente a medias si falla uno. Ausente o
    /// <c>null</c> no crea ninguno; con más de un <c>isPrincipal</c> responde 422 (clave <c>BillingProfiles</c>), y si
    /// ninguno lo pide el primero queda principal.</summary>
    IReadOnlyList<CustomerBillingProfileRequest>? BillingProfiles = null,
    /// <summary>La region escrita a mano del domicilio de un pais **sin** catalogo de regiones (max. 120, recortada, vacia es
    /// <c>null</c>). Excluyente con <c>RegionId</c> (422 <c>customers.region.ambiguous</c>); con <c>CO</c> o un pais con catalogo
    /// se rechaza (422 con la clave <c>RegionName</c>). Ausente la deja en blanco.</summary>
    string? RegionName = null);

public sealed record UpdateCustomerRequest(
    string Name,
    string? BusinessName,
    string IdentificationType,
    string IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string Country,
    Guid? CityId,
    string? CityName,
    Guid? ClassificationId,
    bool VatSurplus,
    /// <summary>Spec 2026-10-26: <c>"Natural"</c> o <c>"Juridica"</c>. Opcional; en un PUT, ausente lo borra.</summary>
    string? PersonType = null,
    /// <summary>Spec impuestos por tipo §9.2: las tasas de retención del cliente (a lo sumo una por país y tipo). Ausente o
    /// <c>null</c> no toca lo guardado (en el alta, ninguna); una lista vacía las quita.</summary>
    IReadOnlyList<Guid>? WithholdingTaxRateIds = null,
    /// <summary>Heredado: el frontend viejo todavía lo manda. Se ignora; la respuesta lo deriva de las tasas asignadas.</summary>
    bool? WithRetention = null,
    /// <summary>Spec ReteICA por empresa §9.3: ausente o <c>null</c> conserva; una lista vacía quita.</summary>
    IReadOnlyList<WithholdingAgentCityRequest>? WithholdingAgentCities = null,
    /// <summary>Como en el alta. El PUT reemplaza: ausente borra la region guardada, igual que <c>CityName</c>.</summary>
    Guid? RegionId = null,
    /// <summary>Como en el alta. El PUT reemplaza: ausente borra la region escrita, igual que <c>RegionId</c>.</summary>
    string? RegionName = null);

/// <summary>
/// Una fila que se importo con exito: su numero de fila en el Excel (2-based; la fila 1 es la
/// cabecera), el CUC que le emitio el backend y su nombre, para que quien subio el archivo pueda
/// ubicarla sin tener que volver a abrirlo.
/// </summary>
/// <summary>
/// <c>Action</c> es <c>"created"</c> o <c>"updated"</c> — mismo estilo de string-enum que
/// <see cref="ImportCustomersResponse.Status"/>, para no agregar un segundo shape de respuesta
/// solo para distinguir los dos casos que <c>ImportCustomersHandler</c> ahora produce.
/// <c>Cuc</c> va en <c>null</c> cuando la fila sólo sumó etiquetas a un cliente incompleto reconocido por su teléfono (tarjeta
/// 846): sigue sin CUC. <c>Name</c> es el de la fila.
/// <c>TagsOnly</c> dice que la fila no tocó la ficha y sólo sumó sus etiquetas. Lo obliga el resumen de la importación de
/// clientes, que lo avisa fila por fila: <c>Cuc</c> en <c>null</c> no alcanza, porque una fila anterior del mismo archivo pudo
/// completar a ese cliente y entonces ésta llega con CUC (tarjeta 858).
/// </summary>
public sealed record ImportedCustomerRow(int RowNumber, string? Cuc, string Name, string Action, bool TagsOnly);

/// <summary>
/// Los campos crudos de una fila del Excel, texto tal cual la persona lo tipeo (recortado,
/// vacio-a-null) — sin importar si esa fila termino siendo valida. Viaja en cada
/// <see cref="ImportRowError"/> para que el modal de errores del frontend pueda ofrecer
/// descargar un Excel ya cargado sólo con las filas que fallaron (<c>ExportFailedCustomerRows</c>)
/// — la persona corrige las celdas marcadas y reimporta ese archivo más chico, en vez del
/// original completo. El modal no edita estos datos in situ: sólo los reenvía tal cual al pedir
/// la descarga.
/// </summary>
public sealed record CustomerImportRowData(
    string? Cuc,
    string Name,
    string? BusinessName,
    string IdentificationType,
    string IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string Department,
    string City,
    string Classification,
    string? Retefuente,
    /// <summary>Heredado (spec ReteICA por empresa, P9): la columna «ReteICA» salió del Excel. Se queda en el record para no
    /// romper al frontend que reenvía la fila; viaja siempre <c>null</c> y se ignora al recibirlo.</summary>
    string? ReteIca,
    string? VatSurplus,
    /// <summary>Spec 2026-11-10 A22: el valor de la columna «Empresa» tal como vino. Opcional: el frontend viejo no lo manda.</summary>
    string? CompanyIdentificationNumber = null,
    /// <summary>Spec 2026-11-17: la celda «Etiquetas» tal como vino, para que la fila a corregir la conserve. Última y opcional.</summary>
    string? Tags = null);

/// <summary>
/// Una fila que NO se importo, con lo que la persona que subio el archivo necesita para
/// corregirla: en que fila esta, un codigo de error estable (<c>customers.import.row.*</c>) y el
/// mensaje. <c>Field</c> viaja solo cuando el error es de un campo puntual (una celda vacia, un
/// formato invalido); para errores del par Departamento+Ciudad o de duplicado va <c>null</c>,
/// porque no son culpa de una sola columna.
///
/// <c>RowData</c> viaja siempre — ver <see cref="CustomerImportRowData"/>.
///
/// <c>MergedIntoCuc</c> sólo lo llena <c>customers.import.row.customer_merged</c> (spec 2026-10-24
/// D-F6): el CUC del cliente que quedó, en un campo propio para que el frontend arme el texto con
/// su diccionario sin leer el mensaje. Las demás filas lo traen en <c>null</c>.
/// </summary>
public sealed record ImportRowError(
    int RowNumber,
    string Code,
    string Message,
    string? Field,
    CustomerImportRowData? RowData = null,
    string? MergedIntoCuc = null);

/// <summary>
/// El resultado de una importacion. A diferencia del acuse original (`CLI-01` dejaba el
/// procesamiento del Excel fuera de alcance y `SDD-OD-10` seguia abierta), esta es la Fase 5: el
/// archivo se procesa de verdad, fila por fila, y el cuerpo lleva el detalle completo — ninguna
/// fila valida se pierde porque otra del mismo archivo tenga un error.
///
/// <c>Status</c> reemplaza al <c>"accepted"</c> fijo original con tres valores utiles para la UI:
/// <c>"completed"</c> (todo se importo), <c>"completed_with_errors"</c> (una mezcla) y
/// <c>"failed"</c> (el archivo era valido estructuralmente pero ninguna fila lo era). El endpoint
/// devuelve 202 en los tres casos: el archivo en si se proceso, que es lo que 202 promete. Un
/// archivo estructuralmente invalido (columnas faltantes, sin filas de datos) nunca llega a armar
/// esta respuesta — sale como 422 antes.
/// </summary>
public sealed record ImportCustomersResponse(
    string FileName,
    DateTimeOffset ReceivedAt,
    string Status,
    int TotalRows,
    int ImportedCount,
    int ErrorCount,
    IReadOnlyList<ImportedCustomerRow> Imported,
    IReadOnlyList<ImportRowError> Errors);

/// <summary>
/// El archivo <c>.xlsx</c> de la plantilla de importacion (Fase 6), ya generado y listo para
/// devolver como el cuerpo de la respuesta HTTP.
/// </summary>
public sealed record CustomerImportTemplateFile(byte[] Content, string FileName);

/// <summary>
/// El cuerpo de <c>POST .../customers/import/failed-rows</c>: las filas que el frontend ya
/// recibió como <see cref="ImportRowError.RowData"/> de una importación anterior, tal cual, para
/// devolverlas armadas en un Excel nuevo. El frontend nunca las edita — sólo las reenvía.
/// </summary>
public sealed record ExportFailedCustomerRowsRequest(IReadOnlyList<CustomerImportRowData> Rows);

/// <summary>
/// La respuesta de <c>POST .../customers/export</c>. Confirma que el archivo se genero y se subio,
/// y hasta cuando se puede descargar. Lleva el <c>FileId</c> (BFF, spec 2026-12-12): la pantalla puede ofrecer
/// «Descargar» por <c>POST /files/{fileId}/download-url</c> desde el historial sin depender del correo; el enlace
/// sigue sin viajar en la respuesta.
/// </summary>
public sealed record ExportCustomersResponse(
    Guid FileId,
    string FileName,
    int CustomerCount,
    DateTimeOffset ExpiresAt);

// El catalogo de clasificaciones de cliente: nombre + prefijo, mismo shape que TaxRateDto en
// Catalog. IsActive no viaja en los requests, mismo criterio que Customer: nace activa y solo
// cambia por /deactivate y /activate.
public sealed record ClientClassificationDto(
    Guid Id,
    string Name,
    string Prefix,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ClientClassificationResponse(
    Guid Id,
    string Name,
    string Prefix,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ClientClassificationsResponse(
    IReadOnlyCollection<ClientClassificationResponse> Items);

public sealed record CreateClientClassificationRequest(string Name, string Prefix);

public sealed record UpdateClientClassificationRequest(string Name, string Prefix);

/// <summary>
/// El dueño de un documento repetido, en el <c>existing</c> del 422 <c>customers.customer.identification_taken</c>. Tiene la
/// forma de <c>PosCustomerOptionResponse</c> más <c>Cuc</c>: la pantalla ofrece ir al cliente que ya tiene el documento y,
/// si <c>IsActive</c> es false, explica por qué no se puede usar. <c>Cuc</c> es <c>null</c> en un cliente incompleto (sin
/// CUC aún) y <c>IsComplete</c> dice si falta completarlo; sin esos dos campos la pantalla tendría que pedir la ficha.
/// </summary>
public sealed record CustomerIdentificationOwnerDto(
    Guid Id,
    string Name,
    string IdentificationType,
    string IdentificationNumber,
    string? Cuc,
    bool IsComplete,
    bool IsActive);

/// <summary>
/// Una fila del aviso «este documento ya existe». BFF (§3.2): <c>Match</c> lo calcula el servidor para que la pantalla elija
/// el color por un campo y no comparando tipos ni formatos de número; el resto tiene la forma del dueño de un 422 de documento
/// repetido, que es lo que el formulario ya sabe dibujar.
/// </summary>
public sealed record CustomerIdentificationMatchDto(
    Guid Id,
    string Name,
    string IdentificationType,
    string IdentificationNumber,
    string? Cuc,
    bool IsComplete,
    bool IsActive,
    string Match);

/// <summary>Siempre <c>items</c>, vacía sin coincidencias; sin total: es un aviso, no un listado.</summary>
public sealed record CustomerIdentificationMatchesResponse(IReadOnlyList<CustomerIdentificationMatchDto> Items);

/// <summary>
/// Spec 2026-10-24 §3.3: una clase de anomalía y cuántos grupos tiene. <c>counts</c> viaja con las dos clases siempre, también
/// en cero: las pestañas dibujan su contador sin conocer el enum del backend, y una clase que desaparece de la lista obligaría
/// a la pantalla a saber cuál falta.
/// </summary>
public sealed record CustomerAnomalyCountDto(string Kind, int Groups);

/// <summary>
/// Un cliente dentro de un grupo de anomalías. Trae <c>phone</c> tal cual se escribió y <c>isComplete</c>/<c>isActive</c> como
/// campos para que la pantalla marque al incompleto o al inactivo sin comparar estados; el documento y el CUC son
/// <c>null</c> en un cliente de WhatsApp sin ficha.
/// </summary>
public sealed record CustomerAnomalyCustomerDto(
    Guid Id,
    string Name,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Cuc,
    string? Phone,
    bool IsComplete,
    bool IsActive,
    DateTimeOffset CreatedAt);

/// <summary>
/// Un grupo de clientes con la misma <c>key</c> (el celular en E.164, o el número de documento normalizado), del más viejo al
/// más nuevo. <c>truncated</c> existe siempre: un grupo de más de 50 se corta y la pantalla lo dice sin contar ni conocer el
/// tope.
/// </summary>
public sealed record CustomerAnomalyGroupDto(string Key, IReadOnlyList<CustomerAnomalyCustomerDto> Customers, bool Truncated);

/// <summary>
/// Pagina grupos, no clientes, y <c>total</c> son los grupos de la clase pedida: la pantalla pagina lo que dibuja. <c>counts</c>
/// lleva las dos clases para los contadores de las pestañas.
/// </summary>
public sealed record CustomerAnomaliesResponse(
    IReadOnlyList<CustomerAnomalyCountDto> Counts,
    IReadOnlyList<CustomerAnomalyGroupDto> Groups,
    int Total,
    int Page,
    int PageSize);

/// <summary>
/// Una de las partes de la fusión, tal como la confirmación la dibuja: quién es, con qué documento y si se puede
/// fusionar. BFF: <c>Version</c> es la de <c>Customer</c> —un entero— y es el <c>If-Match</c> que el POST de la fusión
/// manda (B1), así el cliente no tiene que pedir la ficha aparte para conseguirla. <c>IdentificationType</c>,
/// <c>IdentificationNumber</c> y <c>Cuc</c> son <c>null</c> en una ficha incompleta; <c>IsComplete</c> e <c>IsActive</c>
/// dejan marcar en la pantalla qué fila no podría quedar.
/// </summary>
public sealed record CustomerMergePartyDto(
    Guid Id,
    string Name,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Cuc,
    bool IsComplete,
    bool IsActive,
    long Version,
    string? PersonType = null);

/// <summary>Una clase de lo que la fusión mueve al que queda, con cuántas hay. <c>Kind</c> viaja con el nombre del enum.</summary>
public sealed record CustomerMergeMoveDto(string Kind, int Count);

/// <summary>
/// La vista previa de una fusión (§3.4). BFF: <c>Moves</c> viaja con las nueve clases siempre (<c>Contacts</c> al final), en el orden del enum y también
/// en cero, para que la confirmación dibuje en gris la que está en cero sin conocer el enum; <c>Tags</c> son las que el que
/// queda gana de verdad (sin repetir y dentro del tope), no las que traen los fusionados. <c>FilledFields</c> son nombres
/// de <c>CustomerMergeField</c> (B2): lo que la ficha del que queda recibe. <c>DocumentsDiffer</c> avisa que algún
/// fusionado tiene un número distinto del que queda al normalizar ambos; si a uno de los dos le falta el número, no cuenta.
/// <c>CompanyConflict</c> avisa que el que queda seguiría siendo contacto y además tendría contactos: la vista previa responde 200
/// y el POST de la fusión de esa misma selección responde 422 <c>customers.customer.merge_company_conflict</c>.
/// </summary>
public sealed record CustomerMergePreviewResponse(
    CustomerMergePartyDto Survivor,
    IReadOnlyList<CustomerMergePartyDto> Merged,
    bool DocumentsDiffer,
    IReadOnlyList<CustomerMergeMoveDto> Moves,
    IReadOnlyList<string> FilledFields,
    bool CompanyConflict = false);

/// <summary>D-F5: una etiqueta que no cupo en el que queda. Sólo lo que el aviso nombra: el color y el conteo no hacen falta
/// para decir cuáles no cupieron.</summary>
public sealed record CustomerMergeDroppedTagDto(Guid Id, string Name);

/// <summary>El cuerpo de <c>POST /customers/{survivorId}/merge</c>. Opcional en el binding para que una lista ausente sea un
/// 422 con <c>errors.MergedCustomerIds</c> del validador y no un 400 del deserializador.</summary>
public sealed record MergeCustomersRequest(IReadOnlyList<Guid>? MergedCustomerIds);

/// <summary>El cuerpo de <c>POST /customers/bulk-delete</c>. Opcional en el binding para que una lista ausente sea un 422 con
/// <c>errors.CustomerIds</c> del validador y no un 400 del deserializador.</summary>
public sealed record BulkDeleteCustomersRequest(IReadOnlyList<Guid>? CustomerIds);

/// <summary>
/// La respuesta de la fusión (B3). BFF: los mismos campos que <see cref="CustomerResponse"/>, en el mismo objeto, para que
/// la pantalla repinte la ficha del que quedó con el mismo código que dibuja un <c>GET</c>, más <c>DroppedTags</c>, que viaja
/// siempre (<c>[]</c> si todo cupo) para que el aviso no tenga que distinguir «vacío» de «ausente». Lleva <c>Version</c> como
/// <see cref="CustomerResponse"/> (la prueba de paridad lo exige: un campo en uno y no en el otro se perdería en silencio); una fusión
/// nueva igual pide otra vista previa, que es de donde sale su <c>If-Match</c>.
/// </summary>
public sealed record CustomerMergeResponse(
    Guid Id,
    string? Cuc,
    string Name,
    string? BusinessName,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string? Country,
    CustomerCityDto? City,
    CustomerDepartmentDto? Department,
    string? CityName,
    ClientClassificationDto? Classification,
    IReadOnlyCollection<CustomerAddressDto> Addresses,
    bool WithRetention,
    bool VatSurplus,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsComplete,
    IReadOnlyCollection<TagDto> Tags,
    MarketingConsentDto MarketingConsent,
    CustomerMergedIntoDto? MergedInto,
    string? PersonType,
    CustomerCompanyDto? Company,
    IReadOnlyList<CustomerContactDto> Contacts,
    int ContactCount,
    IReadOnlyList<CustomerMergeDroppedTagDto> DroppedTags,
    IReadOnlyList<CustomerWithholdingTaxRateDto>? WithholdingTaxRates = null,
    IReadOnlyList<CustomerWithholdingAgentCityDto>? WithholdingAgentCities = null,
    /// <summary>Viaja siempre, <c>null</c> incluido (sin <c>JsonIgnore</c>): sin region guardada la ficha no preselecciona nada.</summary>
    CustomerRegionDto? Region = null,
    IReadOnlyList<CustomerBillingProfileDto>? BillingProfiles = null,
    string? RegionName = null,
    long Version = 0)
{
    public IReadOnlyList<CustomerWithholdingTaxRateDto> WithholdingTaxRates { get; init; } = WithholdingTaxRates ?? [];

    public IReadOnlyList<CustomerWithholdingAgentCityDto> WithholdingAgentCities { get; init; } = WithholdingAgentCities ?? [];

    public IReadOnlyList<CustomerBillingProfileDto> BillingProfiles { get; init; } = BillingProfiles ?? [];

    public int BillingProfileLimit { get; init; } = Domain.CustomerBillingProfile.MaxPerCustomer;
}
