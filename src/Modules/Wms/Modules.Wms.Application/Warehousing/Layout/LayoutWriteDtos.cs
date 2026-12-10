using System.Text.Json.Serialization;

namespace Modules.Wms.Application;

// Spec 2026-12-06 (plano de la bodega, Warehouse Studio rebanada 2). Las escrituras son backend for frontend: cada una responde el plano
// ENTERO (LayoutDto, el mismo de GET …/layout) para que el editor lo repinte sin una segunda lectura, y la vista previa trae todos los
// conflictos a la vez porque la pantalla la pide mientras el usuario mueve parámetros.

/// <summary>Las medidas del edificio que el editor guarda. Metros; las tres positivas.</summary>
public sealed record LayoutBuildingRequest(decimal WidthM, decimal LengthM, decimal HeightM);

/// <summary>
/// Un elemento del plano tal como el editor lo manda. <c>Id</c> nulo es un elemento nuevo (el servidor le da el suyo); con id, el existente.
/// <c>Kind</c> (<c>Rack</c>, <c>Zone</c>, <c>Dock</c> o <c>Station</c>) y <c>LocationId</c> llegan como los vuelve a leer <c>GET …/layout</c>. <c>X</c> y <c>Z</c> son la esquina
/// mínima de la huella ya girada, la misma que el visor dibuja: mover y girar no obliga al editor a convertir pivotes. Texto y enums llegan
/// como texto para que un valor malo sea un 422 con su campo y no un error de enlace.
/// <para>Backend for frontend: una mesa de trabajo (<c>Station</c>) nueva trae <c>NewLocation</c> en vez de <c>LocationId</c> y su ubicación se crea en el
/// mismo <c>PUT</c>, para que el editor no haga antes un <c>POST …/locations</c> que dejaría una ubicación huérfana si el plano falla. La respuesta
/// trae el <c>locationId</c> nuevo en el elemento, y el editor lo manda en el siguiente <c>PUT</c>. Va al final; <c>PUT …/layout</c> no usa
/// <c>Idempotency-Key</c>, así que no hace falta omitirlo al serializar.</para>
/// </summary>
public sealed record LayoutElementRequest(
    Guid? Id,
    string? Kind,
    Guid? LocationId,
    string? Name,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal HeightM,
    decimal RotationDeg,
    LayoutElementNewLocationRequest? NewLocation = null);

/// <summary>
/// La ubicación que nace con una mesa de trabajo nueva: un <c>Bin</c> con rol <c>Packing</c>. <c>Code</c> es el de la ubicación; nulo o ausente, el
/// backend le asigna el primer <c>MESA-NN</c> libre, para que la pantalla no tenga que adivinar cuál está libre. <c>ZoneId</c> es la zona
/// de la que cuelga: un bin no va en la raíz, y deducir la zona por la geometría adivinaría con mesas a caballo entre dos zonas.
/// </summary>
public sealed record LayoutElementNewLocationRequest(string? Code, Guid? ZoneId);

/// <summary>
/// Cuerpo de <c>PUT …/warehouses/{id}/layout</c>: el plano entero (edificio y elementos). <c>Version</c> es la que el editor leyó (<c>0</c> si la
/// bodega todavía no tiene plano, y entonces lo crea); una vieja es 412. Los elementos que faltan salen del plano. Sólo crea la ubicación de una
/// mesa de trabajo nueva (<c>NewLocation</c>); nunca edita ni borra ubicaciones: mover una estantería no cambia los códigos de sus ubicaciones.
/// </summary>
public sealed record ReplaceLayoutRequest(long Version, LayoutBuildingRequest? Building, IReadOnlyList<LayoutElementRequest?>? Elements);

/// <summary>El origen del bloque: la esquina mínima de su huella ya girada, en metros desde la esquina del edificio.</summary>
public sealed record RackBlockOriginRequest(decimal X, decimal Z);

/// <summary>La capacidad que llevará cada bin generado. Cada valor es opcional: nulo es «sin límite».</summary>
public sealed record RackBlockCapacityRequest(decimal? MaxWeightKg, decimal? MaxVolumeM3, int? MaxUnits);

/// <summary>
/// Cuerpo de la vista previa y de la generación de estanterías: un pasillo con <c>Sides</c> (1 o 2) lados de <c>RacksPerSide</c> estanterías, cada
/// una con <c>BaysPerRack</c> módulos, <c>Levels</c> niveles y <c>PositionsPerLevel</c> posiciones por nivel y módulo. <c>CodePattern</c> nulo es
/// <c>{aisle}-{side}{rack}-{bay}-{level}-{position}</c>. <c>Role</c> es el de las ubicaciones creadas; las banderas de almacenar y pickear se
/// derivan de él, así el asistente no pregunta dos veces. Implementa <see cref="IIdempotentRequest"/>: la ruta de generación es IK y el
/// hash del reintento sale de este cuerpo.
/// <para>El pasillo cuelga de una zona: <c>ZoneId</c> (existente) y <c>NewZone</c> (se crea con el bloque, con su <c>Role</c> y su envolvente como
/// geometría) son <b>excluyentes</b> y hace falta exactamente uno, para que la pantalla no tenga que crear la zona en otra petición.
/// <c>NewZone</c> va al final y se omite al serializar cuando es nulo: el hash de idempotencia sale de este cuerpo serializado, y un
/// <c>"newZone":null</c> cambiaría el de toda petición con <c>zoneId</c> (un reintento a caballo del despliegue chocaría con su propio recibo).</para>
/// </summary>
public sealed record RackBlockRequest(
    Guid? ZoneId,
    string? AisleCode,
    int RacksPerSide,
    int Sides,
    int BaysPerRack,
    int Levels,
    int PositionsPerLevel,
    decimal BayWidthM,
    decimal DepthM,
    decimal LevelHeightM,
    decimal AisleWidthM,
    RackBlockOriginRequest? Origin,
    decimal RotationDeg,
    string? Role,
    IReadOnlyList<string>? StorageClasses,
    RackBlockCapacityRequest? Capacity,
    string? CodePattern,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RackBlockNewZoneRequest? NewZone = null) : IIdempotentRequest;

/// <summary>La zona que la generación crea junto con el bloque. <c>Code</c> es el de su ubicación (y el nombre de su elemento en el plano).</summary>
public sealed record RackBlockNewZoneRequest(string? Code);

/// <summary>
/// Un problema que la generación tendría. <c>Code</c> es el de su error (<c>wms.layout.out_of_building</c>, <c>wms.layout.overlap</c>,
/// <c>wms.location.code_invalid</c>, <c>wms.location.code_taken</c> o <c>wms.layout.too_many_locations</c>). <c>ElementId</c> y <c>ElementName</c> nombran el
/// elemento que la pantalla resalta: el existente con el que se cruza (<c>overlap</c>) o la estantería (o la zona nueva) del bloque que se sale
/// (<c>out_of_building</c>); <c>LocationCode</c> es el código de la estantería o de la ubicación involucrada. De los códigos viaja el primero de
/// cada clase: un patrón malo daría miles de filas iguales.
/// </summary>
public sealed record RackBlockConflictDto(string Code, Guid? ElementId, string? ElementName, string? LocationCode);

/// <summary>
/// La vista previa de una generación, sin escribir nada: <c>Elements</c> son los elementos que se dibujarían (la zona nueva primero, si se pide
/// <c>newZone</c>, y las estanterías; sus ids son de muestra, no se guardan), <c>LocationCount</c> cuántas ubicaciones crearía, la zona nueva
/// incluida (la pantalla no multiplica niveles por posiciones ni suma la zona), <c>BinCount</c> cuántas de ellas son posiciones (<c>Bin</c>),
/// sin la zona, el pasillo, las estanterías ni los niveles: el editor las cita en su aviso, su resumen y su leyenda y no calcula cifras. Ambas
/// vienen también por encima del tope. <c>SampleCodes</c> son los primeros
/// códigos de bin en orden de generación y <c>Conflicts</c> todos los problemas a la vez (vacía si se puede generar). Un conflicto no es un error:
/// la respuesta es 200.
/// </summary>
public sealed record RackBlockPreviewDto(
    IReadOnlyList<LayoutElementDto> Elements,
    long LocationCount,
    long BinCount,
    IReadOnlyList<string> SampleCodes,
    IReadOnlyList<RackBlockConflictDto> Conflicts);
