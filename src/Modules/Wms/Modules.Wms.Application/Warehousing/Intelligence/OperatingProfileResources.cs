using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Con qué cuenta un perfil, leído igual por el diagnóstico y por la simulación (spec 2026-12-07 §5). Un id que ya no existe no aporta
/// nada. En un operario, una lista vacía de zonas o de tipos de equipo significa todas (M-17).
/// </summary>
internal static class OperatingProfileResources
{
    // Claves de OperatingProfileCatalog.Rules que el cálculo mira.
    public const string RespectEquipmentCapacity = "RespectEquipmentCapacity";
    public const string RespectEquipmentRestrictions = "RespectEquipmentRestrictions";
    public const string OperatorsOnlyInTheirZones = "OperatorsOnlyInTheirZones";
    public const string OperatorsOnlyWithTheirEquipment = "OperatorsOnlyWithTheirEquipment";
    public const string UrgentNeverWaitsForGroup = "UrgentNeverWaitsForGroup";
    public const string NoGroupPastCutoff = "NoGroupPastCutoff";

    /// <summary>Los equipos del perfil que existen en la bodega y están activos.</summary>
    public static IReadOnlyList<Equipment> UsableEquipment(OperatingProfileSettings profile, IEnumerable<Equipment> equipment) =>
        [.. equipment.Where(item => item.Status == EquipmentStatus.Active && profile.EquipmentIds.Contains(item.Id))];

    /// <summary>Los operarios que recogen y siguen siendo miembros activos, en el orden del perfil.</summary>
    public static IReadOnlyList<OperatorQualification> Pickers(
        OperatingProfileSettings profile, IReadOnlySet<Guid> activeMemberIds) =>
        [.. profile.Operators.Where(item => item.Picks && activeMemberIds.Contains(item.MemberId))];

    /// <summary><paramref name="zoneChain"/> es la zona y las que la contienen: habilitar la de afuera cubre las de adentro.</summary>
    public static bool CoversZone(IReadOnlyList<Guid> enabledZones, IReadOnlyList<Guid> zoneChain) =>
        enabledZones.Count == 0 || zoneChain.Any(enabledZones.Contains);
}
