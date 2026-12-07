using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Comprueba contra la base los ids que un perfil operativo nombra (spec 2026-12-07 §5.3). El perfil guarda <see cref="Guid"/> sin FK
/// (una versión vieja tiene que seguir legible cuando un equipo o un turno se borra), así que la validez se mira <b>al guardar</b>.
/// Junta todas las fallas y devuelve el mapa por ruta exacta (<c>profile.operators[0].memberId</c>): una sola excepción, no una por
/// campo. Una consulta por conjunto, nunca una por id. Corre antes del candado: no lee nada que el candado proteja.
/// </summary>
public sealed class OperatingProfileReferences(
    IEquipmentRepository equipment,
    IEquipmentTypeRepository equipmentTypes,
    IWarehouseShiftScheduleRepository schedules,
    IWmsMemberDirectory members)
{
    private const string EquipmentGone = "El equipo ya no existe en esta bodega.";
    private const string NotAZone = "Elige una zona de esta bodega.";
    private const string MemberGone = "La persona ya no está activa en la empresa.";
    private const string ShiftNotHere = "El turno no es de esta bodega.";
    private const string EquipmentTypeGone = "El tipo de equipo ya no existe.";

    /// <summary>El mapa de errores por ruta; vacío si todo existe. «Equipo inexistente» es borrado o de otra bodega, en cualquier
    /// estado (un equipo en mantenimiento o retirado se acepta).</summary>
    public async Task<IReadOnlyDictionary<string, string[]>> FindProblemsAsync(
        Guid tenantId, Warehouse warehouse, OperatingProfileSettings profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(profile);

        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var warehouseId = warehouse.Id.Value;

        if (profile.EquipmentIds.Count > 0)
        {
            var known = (await equipment.ListAsync(tenantId, warehouseId, cancellationToken)).Select(item => item.Id).ToHashSet();
            Flag(problems, "profile.equipmentIds", profile.EquipmentIds, known, EquipmentGone);
        }

        // Zonas: una ubicación de esta bodega, de tipo Zone y no virtual.
        var zones = warehouse.Locations
            .Where(location => location.Kind == LocationKind.Zone && !location.IsVirtual)
            .Select(location => location.Id.Value)
            .ToHashSet();
        if (profile.Sorting?.ZoneLocationId is { } sortingZone && !zones.Contains(sortingZone))
        {
            problems["profile.sorting.zoneLocationId"] = [NotAZone];
        }

        if (profile.Operators.Count == 0)
        {
            return problems;
        }

        var memberIds = profile.Operators.Select(item => item.MemberId).Distinct().ToList();
        var active = await members.FindActiveAsync(tenantId, memberIds, cancellationToken);
        var shiftIds = profile.Operators.Any(item => item.ShiftId is not null)
            ? (await schedules.FindAsync(tenantId, warehouseId, cancellationToken))?.Shifts.Select(shift => shift.Id).ToHashSet() ?? []
            : [];
        var typeIds = profile.Operators.Any(item => item.EquipmentTypeIds.Count > 0)
            ? (await equipmentTypes.ListAsync(tenantId, cancellationToken)).Select(usage => usage.Type.Id).ToHashSet()
            : [];

        for (var index = 0; index < profile.Operators.Count; index++)
        {
            var item = profile.Operators[index];
            var path = $"profile.operators[{index}]";
            if (!active.Contains(item.MemberId))
            {
                problems[$"{path}.memberId"] = [MemberGone];
            }

            if (item.ShiftId is { } shiftId && !shiftIds.Contains(shiftId))
            {
                problems[$"{path}.shiftId"] = [ShiftNotHere];
            }

            Flag(problems, $"{path}.zoneLocationIds", item.ZoneLocationIds, zones, NotAZone);
            Flag(problems, $"{path}.equipmentTypeIds", item.EquipmentTypeIds, typeIds, EquipmentTypeGone);
        }

        return problems;
    }

    private static void Flag(
        Dictionary<string, string[]> problems, string path, IReadOnlyList<Guid> ids, HashSet<Guid> known, string message)
    {
        for (var index = 0; index < ids.Count; index++)
        {
            if (!known.Contains(ids[index]))
            {
                problems[$"{path}[{index}]"] = [message];
            }
        }
    }
}
