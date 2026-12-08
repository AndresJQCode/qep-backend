using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-06 (plano de la bodega para el visor, Warehouse Studio rebanada 1). Las lecturas son backend for frontend: cada
// campo es lo que la pantalla dibuja y nada se cuenta del lado del cliente.

/// <summary>Medidas del edificio en metros. Sin plano la bodega no tiene edificio: <see cref="LayoutDto.Building"/> es <c>null</c>.</summary>
public sealed record LayoutBuildingDto(decimal WidthM, decimal LengthM, decimal HeightM);

/// <summary>
/// Un elemento del plano. <c>X</c> y <c>Z</c> son metros desde la esquina del edificio y <c>RotationDeg</c> grados sobre el eje
/// vertical. <c>Kind</c> es <c>Rack</c>, <c>Zone</c>, <c>Dock</c> o <c>Station</c> (mesa de trabajo). <c>LocationId</c> es nulo si el elemento
/// no está atado a una ubicación;<c>Levels</c> y <c>Positions</c> son nulos donde no aplican (una zona no tiene niveles).
/// <para>
/// <b>Pivote de <c>RotationDeg</c></b> (decisión del spec 2026-12-07, D-11): <c>X</c> y <c>Z</c> son la esquina mínima (menor x, menor z)
/// del rectángulo que ocupa el elemento <b>ya girado</b> <c>RotationDeg</c> sobre el eje vertical, no la esquina del elemento sin girar;
/// <c>WidthM</c> y <c>DepthM</c> son las medidas del elemento sin girar. Quien escriba el plano (Warehouse Studio, rebanada 2) hereda
/// esta regla: la pantalla dibuja la huella girada en esa esquina sin recalcular el pivote.
/// </para>
/// </summary>
public sealed record LayoutElementDto(
    Guid Id,
    string Kind,
    Guid? LocationId,
    string Name,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal HeightM,
    decimal RotationDeg,
    int? Levels,
    int? Positions);

/// <summary>
/// <c>Version</c> es la del plano (0 si todavía no hay). Sin plano: <c>Building</c> nulo y <c>Elements</c> vacío. <c>ElementKinds</c> son los
/// tipos de elemento que este backend admite, en el orden del enum. Backend for frontend (spec 2026-12-07, mesa de trabajo): la pantalla
/// ofrece «Mesa de trabajo» sólo si el backend la nombra, y de un plano vacío no puede deducirlo. Es una propiedad de sólo lectura y no un
/// parámetro porque vale lo mismo en toda respuesta.
/// </summary>
public sealed record LayoutDto(long Version, LayoutBuildingDto? Building, IReadOnlyList<LayoutElementDto> Elements)
{
    private static readonly string[] KindNames = Enum.GetNames<LayoutElementKind>();

    public IReadOnlyList<string> ElementKinds { get; } = KindNames;
}

/// <summary>
/// Una ubicación hoja dibujable con su estado de pantalla. <c>DisplayState</c> lo decide el backend (spec §4) y
/// <c>OccupancyPct</c> va de 0 a 100. <c>Units</c> suma lo que hay físicamente (todos los estados de saldo).
/// </summary>
public sealed record LayoutBinDto(
    Guid LocationId,
    string Code,
    Guid ElementId,
    int Level,
    int Position,
    string Role,
    string DisplayState,
    decimal OccupancyPct,
    decimal Units,
    int HandlingUnitCount);

/// <summary>
/// Los totales de toda la bodega, sin los filtros de la consulta: la pantalla no cuenta ni recuenta al filtrar. <c>Occupied</c> sigue
/// sumando tres estados (<c>Occupied</c>, <c>Partial</c> y <c>Reserved</c>), como siempre; <c>ByDisplayState</c> los separa para la barra
/// por estado de la pantalla, y la suma de sus siete conteos es <c>All</c>. <c>WithStock</c> son las hojas con existencias («Con
/// inventario») y <c>OccupancyPct</c> sigue siendo <c>WithStock / All</c>.
/// </summary>
public sealed record LayoutBinTotalsDto(
    int All,
    int Available,
    int Occupied,
    int Blocked,
    decimal OccupancyPct,
    LayoutDisplayStateCountsDto ByDisplayState,
    int WithStock);

/// <summary>
/// Cuántas hojas hay en cada uno de los siete estados, cada uno con su propio estado y sin sumar otros. Es un objeto de siete propiedades
/// y no una lista de rebanadas: es de tamaño fijo y viaja completo, también en cero, para que la pantalla no tenga que conocer el enum
/// <c>LayoutDisplayState</c> para dibujar el estado que falta (el mismo criterio de <c>ReportStatusSliceDto</c>). Las claves salen en
/// camelCase (<c>available</c>, <c>occupied</c>…); el <c>displayState</c> de cada hoja sigue siendo el nombre del enum.
/// </summary>
public sealed record LayoutDisplayStateCountsDto(
    int Available, int Occupied, int Partial, int Reserved, int Blocked, int Inactive, int Quarantine);

/// <summary>
/// La ocupación de una zona, un pasillo o una estantería. Cada una vive en una lista plana de <c>/layout/bins</c> y no en el elemento del
/// plano porque los pasillos no son elementos y <c>GET /layout</c> es sólo geometría. <c>Name</c> es el del elemento del plano atado a la
/// ubicación, o su <c>Code</c> si no tiene (<c>ElementId</c> nulo): <c>Location</c> no tiene nombre propio. <c>Kind</c> es el
/// <c>LocationKind</c> (<c>Zone</c>, <c>Aisle</c> o <c>Rack</c>) y <c>Role</c> el rol de la ubicación, porque la barra de zona de la
/// maqueta se colorea por rol sin cruzar con <c>GET /locations</c>. <c>Locations</c> son las hojas dibujables debajo, <c>WithStock</c> las
/// que tienen existencias y <c>OccupancyPct</c> es <c>WithStock / Locations</c> a un decimal: la misma fórmula (y el mismo nombre) que
/// <c>totals.occupancyPct</c>, no el promedio de ocupación de cada bin.
/// </summary>
public sealed record LayoutGroupOccupancyDto(
    Guid LocationId,
    Guid? ElementId,
    string Code,
    string Name,
    string Kind,
    string Role,
    int Locations,
    int WithStock,
    decimal OccupancyPct);

/// <summary>
/// Un aviso de «Requiere atención»: <c>Blocked</c> y <c>Quarantine</c> con su conteo, o <c>MostOccupiedZone</c> con la zona. Sólo hay
/// entradas con algo que atender; es una lista de avisos y no una colección de tamaño fijo, y la pantalla no necesita conocer el enum
/// para dibujar «nada que atender». <c>Blocked</c> y <c>Quarantine</c> traen <c>Count</c> y <c>DisplayState</c>. <c>MostOccupiedZone</c>
/// trae la zona con mayor <c>OccupancyPct</c> entre las de 20 hojas o más (el umbral de la maqueta; una zona de tres bins con dos
/// ocupados no es noticia): <c>Count</c> son sus hojas con existencias, y <c>ZoneId</c>, <c>ZoneName</c> y <c>OccupancyPct</c> la
/// describen, porque la pantalla selecciona o filtra la zona por id y escribe «es la más ocupada: N %».
/// </summary>
public sealed record LayoutAttentionDto(
    string Kind, int Count, string? DisplayState, Guid? ZoneId, string? ZoneName, decimal? OccupancyPct);

/// <summary>
/// Las hojas filtradas y, de toda la bodega y sin los filtros, los totales, la ocupación por zona, pasillo y estantería y los avisos de
/// «Requiere atención»: la pantalla no cuenta en el navegador. Los grupos van en la raíz y no dentro de <c>Totals</c> porque los totales
/// son números y los grupos son colecciones.
/// </summary>
public sealed record LayoutBinsDto(
    IReadOnlyList<LayoutBinDto> Items,
    LayoutBinTotalsDto Totals,
    IReadOnlyList<LayoutGroupOccupancyDto> ByZone,
    IReadOnlyList<LayoutGroupOccupancyDto> ByAisle,
    IReadOnlyList<LayoutGroupOccupancyDto> ByRack,
    IReadOnlyList<LayoutAttentionDto> Attention);

/// <summary>Una línea de existencias de la ficha. Producto y variante salen de Catalog y pueden faltar si ya no existe.</summary>
public sealed record LayoutBinStockDto(
    Guid VariantId,
    string? ProductName,
    string? VariantName,
    string? VariantCode,
    Guid? LotId,
    string? LotCode,
    string Status,
    decimal OnHand,
    decimal Reserved,
    Guid? HandlingUnitId);

public sealed record LayoutBinHandlingUnitDto(Guid Id, string Code, string Status);

/// <summary>
/// Un movimiento del ledger que entra o sale de la ubicación de la ficha. Sin dirección <c>In</c>/<c>Out</c>: la lectura trae los códigos
/// de origen y destino y no sus ids, y el código sólo es único por bodega, así que comparar códigos podría mentir; la pantalla escribe
/// «desde → hacia», como la historia de existencias. Son los 10 más recientes (del más nuevo al más viejo), de las dos puntas del
/// movimiento. <c>ProductName</c> y <c>VariantCode</c> salen de Catalog y pueden faltar si la variante ya no existe.
/// </summary>
public sealed record LayoutBinMovementDto(
    Guid Id,
    DateTimeOffset OccurredAt,
    string Reason,
    decimal Quantity,
    string FromLocationCode,
    string ToLocationCode,
    Guid VariantId,
    string? ProductName,
    string? VariantCode,
    string? LotCode);

/// <summary>
/// La ficha de una ubicación del visor: dónde está (zona, pasillo, estantería, nivel, posición), cómo está, qué guarda y sus últimos
/// movimientos. No trae el peso ocupado (kg): el modelo no lo guarda (los saldos no tienen peso y nada fija si <c>WeightKg</c> de la
/// variante es por unidad base), y derivarlo sería inventar esa semántica.
/// </summary>
public sealed record LayoutBinDetailDto(
    Guid LocationId,
    string Code,
    string Path,
    string Kind,
    string Role,
    string Status,
    string DisplayState,
    string? ZoneCode,
    string? AisleCode,
    string? RackCode,
    string? LevelCode,
    int? Level,
    int? Position,
    int? MaxUnits,
    decimal? MaxWeightKg,
    decimal? MaxVolumeM3,
    decimal OccupancyPct,
    decimal Units,
    IReadOnlyList<LayoutBinStockDto> Stock,
    IReadOnlyList<LayoutBinHandlingUnitDto> HandlingUnits,
    IReadOnlyList<LayoutBinMovementDto> RecentMovements);
