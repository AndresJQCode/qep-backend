using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-06 §2.2 y §2.5: los errores del plano son de dominio con extensiones, como HandlingUnitSplitLocationException: el 422 lo arma
// ApiExceptionHandler y la pantalla lee las extensiones para decir qué elemento (y con cuál otro) falló.

/// <summary>422 <c>wms.layout.out_of_building</c>: el elemento se sale del edificio, es más alto que él o la bodega no tiene plano. Sin plano
/// <c>elementId</c> es nulo.</summary>
public sealed class LayoutOutOfBuildingException(Guid? elementId, string elementName)
    : DomainException(
        WmsErrorCodes.LayoutOutOfBuilding,
        elementId is null
            ? "La bodega no tiene plano: define el edificio antes de colocar estanterías."
            : $"«{elementName}» queda fuera del edificio."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["elementId"] = elementId, ["elementName"] = elementName };
}

/// <summary>422 <c>wms.layout.overlap</c>: el elemento se cruza con otro. <c>otherElementId</c> y <c>otherElementName</c> nombran con cuál.</summary>
public sealed class LayoutOverlapException(Guid elementId, string elementName, Guid otherElementId, string otherElementName)
    : DomainException(
        WmsErrorCodes.LayoutOverlap,
        $"«{elementName}» se cruza con «{otherElementName}»."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["elementId"] = elementId,
        ["elementName"] = elementName,
        ["otherElementId"] = otherElementId,
        ["otherElementName"] = otherElementName,
    };
}

/// <summary>422 <c>wms.layout.element_in_use</c>: no se borra un elemento cuyas ubicaciones tienen existencias, placas, tareas o historia, o
/// de las que cuelga otro elemento del plano.</summary>
public sealed class LayoutElementInUseException(Guid elementId, string elementName)
    : DomainException(
        WmsErrorCodes.LayoutElementInUse,
        $"«{elementName}» no se puede borrar: sus ubicaciones tienen existencias, placas, tareas o historial."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["elementId"] = elementId, ["elementName"] = elementName };
}

/// <summary>422 <c>wms.layout.too_many_locations</c>: la generación crearía <c>locationCount</c> ubicaciones y el tope es <c>maxLocations</c>.
/// <c>locationCount</c> viene saturado en <see cref="long.MaxValue"/> si el producto no cabe.</summary>
public sealed class LayoutTooManyLocationsException(long locationCount, int maxLocations)
    : DomainException(
        WmsErrorCodes.LayoutTooManyLocations,
        $"La generación crearía más ubicaciones de las permitidas ({maxLocations} por generación): reduce estanterías, niveles o posiciones."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["locationCount"] = locationCount, ["maxLocations"] = maxLocations };
}
