namespace Modules.Wms.Domain.Warehousing;

/// <summary>Lo que un equipo de picking no puede hacer o exige (spec 2026-12-07). Los nombres viajan por la API y viven en
/// <c>CK_equipment_restrictions</c>.</summary>
public enum EquipmentRestriction
{
    NoRackAisles,
    RequiresCertifiedOperator,
    FloorLevelOnly,
    NoFragile,
}
