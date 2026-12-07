using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// El plano del agregado a su DTO. Es <b>el</b> mapeo: <c>GET …/layout</c> y las tres escrituras (<c>PUT</c>, generar y borrar) lo comparten, así que lo que
/// una escritura devuelve es idéntico a lo que el GET leería después y el editor repinta sin releer. Por nombre y luego por id: el orden es estable
/// entre lecturas, que es lo que el visor compara al repintar.
/// </summary>
public static class LayoutDtoMapper
{
    public static LayoutDto ToDto(WarehouseLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return new LayoutDto(
            layout.Version,
            new LayoutBuildingDto(layout.WidthM, layout.LengthM, layout.HeightM),
            [.. layout.Elements
                .OrderBy(element => element.Name, StringComparer.Ordinal)
                .ThenBy(element => element.Id)
                .Select(ToDto)]);
    }

    public static LayoutElementDto ToDto(LayoutElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new LayoutElementDto(
            element.Id,
            element.Kind.ToString(),
            element.LocationId,
            element.Name,
            element.XM,
            element.ZM,
            element.WidthM,
            element.DepthM,
            element.HeightM,
            element.RotationDeg,
            element.Levels,
            element.Positions);
    }

    /// <summary>Un borrador de la generación como lo dibujaría el plano (sus ids son de muestra en la vista previa).</summary>
    public static LayoutElementDto ToDto(LayoutElementDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new LayoutElementDto(
            draft.Id ?? Guid.Empty,
            draft.Kind.ToString(),
            draft.LocationId,
            draft.Name,
            draft.X,
            draft.Z,
            draft.WidthM,
            draft.DepthM,
            draft.HeightM,
            draft.RotationDeg,
            draft.Levels,
            draft.Positions);
    }
}
