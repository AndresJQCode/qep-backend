namespace Modules.Wms.Domain.Warehousing;

/// <summary>Estado de un equipo (spec 2026-12-07). Los nombres viajan por la API y viven en <c>CK_equipment_status</c>.</summary>
public enum EquipmentStatus
{
    Active,
    Maintenance,
    Retired,
}
