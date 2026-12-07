namespace Modules.Wms.Domain.Warehousing;

/// <summary>Cómo se recoge con un equipo (spec 2026-12-07). Los nombres viajan por la API y viven en <c>CK_equipment_picking_modes</c>.</summary>
public enum PickingMode
{
    SingleOrder,
    BatchSortAfter,
    BatchSortOnCart,
}
