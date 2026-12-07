namespace Modules.Wms.Application;

/// <summary>
/// Una bodega para la lista y el formulario. <c>LocationCount</c> excluye las virtuales: la lista de bodegas muestra «ubicaciones
/// configuradas» y las cuatro virtuales (SUPPLIER, CUSTOMER, ADJUSTMENT, TRANSIT) existen siempre, así que contarlas haría que una
/// bodega recién creada dijera tener ubicaciones que nadie configuró. Por lo mismo tampoco cuenta HANDLING (T6, V-25): es física,
/// pero la crea y la cuida el sistema.
/// <para><c>CrossDockEnabled</c> y <c>CrossDockMaxWaitHours</c> (spec T8 §6.3) viajan con la bodega porque el formulario que los edita
/// (<c>PUT …/cross-dock</c>) usa la versión de la bodega: con una lectura aparte la pantalla podría tener dos versiones distintas.</para>
/// <para>País de la bodega (spec 2026-12-05, BFF): <c>CityName</c> es un solo campo para los dos carriles —el nombre DIVIPOLA resuelto
/// con <c>CO</c>, el escrito fuera de <c>CO</c>— para que la lista pinte la ciudad sin conocer el país. <c>DepartmentId</c> y
/// <c>DepartmentName</c> sólo salen con <c>CO</c> (los necesita el selector de municipio) y <c>Region</c> sólo fuera de <c>CO</c>, con
/// su nombre para pintarla sin otra consulta; si Geography ya no la devuelve sale nula (referencia blanda, como proveedores).</para>
/// </summary>
public sealed record WarehouseDto(
    Guid Id,
    string Code,
    string Name,
    Guid? CityId,
    string? CityName,
    Guid? DepartmentId,
    string? DepartmentName,
    bool IsActive,
    long Version,
    int LocationCount,
    bool IsPrincipal,
    Guid? GeneralLocationId,
    bool CrossDockEnabled = false,
    int CrossDockMaxWaitHours = 24,
    string Country = "CO",
    WarehouseRegionDto? Region = null);

/// <summary>La región (provincia) de una bodega fuera de Colombia, con su nombre para pintarla sin otra consulta.</summary>
public sealed record WarehouseRegionDto(Guid Id, string Name);

public sealed record WarehousesDto(IReadOnlyList<WarehouseDto> Items);

/// <summary>Cuerpo de <c>POST /warehouses</c>. El código lo normaliza el dominio (P-4): «bog» queda «BOG». <c>Country</c> ausente o en
/// blanco es <c>CO</c>: la SPA vieja y Android no lo mandan. Con <c>CO</c> la ciudad va por <c>CityId</c> (DIVIPOLA); fuera de
/// <c>CO</c>, por <c>CityName</c> escrito y <c>RegionId</c> de Geography.</summary>
public sealed record CreateWarehouseRequest(
    string Code,
    string Name,
    Guid? CityId,
    string? Country = null,
    string? CityName = null,
    Guid? RegionId = null);

/// <summary>Cuerpo de <c>PUT /warehouses/{id}</c>. No lleva código: el código es la clave de las etiquetas y no se cambia. Los tres
/// campos de ubicación nuevos van al final y con default para que un cliente viejo siga enlazando.</summary>
public sealed record UpdateWarehouseRequest(
    string Name,
    Guid? CityId,
    bool IsActive,
    long Version,
    string? Country = null,
    string? CityName = null,
    Guid? RegionId = null);

/// <summary>Cuerpo de <c>PUT /warehouses/{id}/principal</c>: sólo la versión que la pantalla leyó, como el resto de la API de Wms.</summary>
public sealed record SetPrincipalWarehouseRequest(long Version);

/// <summary>Cuerpo de <c>PUT /warehouses/{id}/cross-dock</c> (spec T8 §6.1), con la versión de la bodega.</summary>
public sealed record SetWarehouseCrossDockRequest(bool Enabled, int MaxWaitHours, long Version);

/// <summary>Cuerpo de <c>POST /warehouses/{id}/locations</c>. <c>Kind</c> y <c>Role</c> viajan por nombre; el código lo normaliza el
/// dominio (P-4).</summary>
public sealed record LocationRequest(
    Guid? ParentId,
    string Code,
    string Kind,
    string Role,
    bool AllowsStorage,
    bool AllowsPicking,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3,
    int? MaxUnits,
    int PutawayPriority,
    IReadOnlyList<string>? StorageClasses);

/// <summary>Cuerpo de <c>PUT …/locations/{id}</c>: lo mismo más el <c>status</c> y la versión. No hay <c>isActive</c>: una ubicación
/// se bloquea o se borra.</summary>
public sealed record UpdateLocationRequest(
    Guid? ParentId,
    string Code,
    string Kind,
    string Role,
    bool AllowsStorage,
    bool AllowsPicking,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3,
    int? MaxUnits,
    int PutawayPriority,
    IReadOnlyList<string>? StorageClasses,
    string Status,
    long Version);

/// <summary>Cuerpo de <c>POST …/locations/labels</c> (RF-004): las ubicaciones a imprimir, de 1 a 500.</summary>
public sealed record LocationLabelsRequest(IReadOnlyList<Guid> LocationIds);

/// <summary>Un nodo del árbol, plano: el cliente arma el árbol con <c>ParentId</c> y se ordena por <c>Path</c>.</summary>
public sealed record LocationDto(
    Guid Id,
    Guid WarehouseId,
    Guid? ParentId,
    string Code,
    string Path,
    string Kind,
    string Role,
    bool IsVirtual,
    bool AllowsStorage,
    bool AllowsPicking,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3,
    int? MaxUnits,
    int PutawayPriority,
    IReadOnlyList<string> StorageClasses,
    string Status,
    long Version);

public sealed record LocationsDto(IReadOnlyList<LocationDto> Items);

/// <summary>Lo mínimo que la app de bodega necesita para resolver un código escaneado, sin el peso del árbol completo.</summary>
public sealed record ScannableLocationDto(Guid Id, string Code, string Path, string Role);

/// <summary>El <c>Etag</c> deja que la app guarde la lista y sólo la baje otra vez cuando cambió una ubicación no virtual (las
/// virtuales no se escanean ni cambian).</summary>
public sealed record ScannableLocationsDto(IReadOnlyList<ScannableLocationDto> Items, string Etag);

/// <summary>Cuerpo de <c>POST /owners</c>. Siempre crea un <c>Client</c>: el <c>Self</c> sólo lo escribe el provisioner.</summary>
public sealed record CreateOwnerRequest(string Name, string? Identification, string? ContactEmail);

/// <summary>Cuerpo de <c>PUT /owners/{id}</c>.</summary>
public sealed record UpdateOwnerRequest(string Name, string? Identification, string? ContactEmail, bool IsActive, long Version);

/// <summary><c>Kind</c> viaja por nombre (<c>Self</c> | <c>Client</c>): la pantalla oculta el listado cuando sólo está el Self.</summary>
public sealed record OwnerDto(Guid Id, string Kind, string Name, string? Identification, string? ContactEmail, bool IsActive, long Version);

public sealed record OwnersDto(IReadOnlyList<OwnerDto> Items);

/// <summary>Cuerpo de <c>POST /uoms</c>. El código lo normaliza el dominio (P-4): «caja» queda «CAJA».</summary>
public sealed record CreateUomRequest(string Code, string Name, int Precision);

public sealed record UomDto(string Code, string Name, int Precision, bool IsSystem);

public sealed record UomsDto(IReadOnlyList<UomDto> Items);

/// <summary>Una presentación del perfil («CAJA x12»). Se reemplaza entera con el <c>PUT</c>: la lista que llega es la que queda.</summary>
public sealed record UomConversionRequest(string Code, decimal Factor, string? Barcode);

/// <summary>Cuerpo de <c>PUT /variant-profiles/{variantId}</c>. <c>Tracking</c> viaja por nombre (<c>None</c> | <c>Lot</c> |
/// <c>Serial</c>); <c>Version</c> es 0 cuando el perfil aún no existe y el <c>PUT</c> lo crea (P-8). <c>IsFragile</c>, <c>IsBulky</c> y
/// <c>SpecialHandling</c> (spec 2026-12-07) son <c>bool?</c> a propósito: este record es posicional, y una consola que no los mandara
/// con un <c>bool</c> a secas los apagaría en cada edición. <c>null</c> conserva el valor guardado; al crear, es <c>false</c>.</summary>
public sealed record UpdateVariantProfileRequest(
    string BaseUom,
    int BaseUomPrecision,
    string Tracking,
    bool TracksExpiry,
    decimal? WeightKg,
    decimal? VolumeM3,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    string? StorageClass,
    string? DisplayUom,
    IReadOnlyList<UomConversionRequest> Conversions,
    long Version,
    bool? IsFragile = null,
    bool? IsBulky = null,
    bool? SpecialHandling = null);

/// <summary>El <c>Id</c> es <c>Guid.Empty</c> mientras el perfil no existe (el default calculado en memoria).</summary>
public sealed record UomConversionDto(Guid Id, string Code, decimal Factor, string? Barcode);

/// <summary>
/// El perfil con lo que la pantalla necesita para dibujarlo sin otra llamada: nombre y código de la variante (de Catalog) y
/// <c>HasStock</c>, que dice si el selector de rastreo se deshabilita (RF-010). <c>Version</c> 0 significa «aún sin guardar».
/// </summary>
public sealed record VariantProfileDto(
    Guid VariantId,
    Guid ProductId,
    string ProductName,
    string VariantCode,
    string VariantName,
    string? Barcode,
    string BaseUom,
    int BaseUomPrecision,
    string Tracking,
    bool TracksExpiry,
    decimal? WeightKg,
    decimal? VolumeM3,
    decimal? LengthCm,
    decimal? WidthCm,
    decimal? HeightCm,
    string? StorageClass,
    string? DisplayUom,
    IReadOnlyList<UomConversionDto> Conversions,
    bool HasStock,
    long Version,
    // Spec 2026-12-07 (perfil operativo): las marcas de manejo, siempre presentes (false sin fila) para pintar las tres casillas.
    bool IsFragile,
    bool IsBulky,
    bool SpecialHandling);

public sealed record VariantProfilesDto(IReadOnlyList<VariantProfileDto> Items);
