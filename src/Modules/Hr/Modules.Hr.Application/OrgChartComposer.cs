using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Arma el organigrama: quién ocupa cada cargo hoy, qué cargos se muestran, a cuál reporta cada uno y el orden. El enmascarado vive
/// acá: quien llama decide <c>canReadContract</c> con su propio permiso.
/// </summary>
internal static class OrgChartComposer
{
    private static readonly StringComparer NameOrder = StringComparer.CurrentCultureIgnoreCase;

    public static OrgChartDto Compose(OrgChartSnapshot snapshot, DateOnly today, bool canReadContract)
    {
        // Por empleado, el registro que rige hoy: la misma función de la lista de empleados.
        var holders = snapshot.Assignments
            .GroupBy(assignment => assignment.EmployeeId)
            .Select(records => EffectiveDated.CurrentOf(records.ToList(), today))
            .ToLookup(
                assignment => assignment.PositionId,
                assignment => new OrgChartHolderDto(
                    assignment.EmployeeId.Value, $"{assignment.FirstName} {assignment.LastName}", assignment.SiteName));

        var positions = snapshot.Positions.ToDictionary(position => position.Id);
        // La visibilidad se decide antes de enmascarar: un archivado con ocupantes sale aunque no se puedan ver sus nombres.
        var visible = snapshot.Positions
            .Where(position => !position.Archived || holders.Contains(position.Id))
            .Select(position => position.Id)
            .ToHashSet();

        var items = snapshot.Positions
            .Where(position => visible.Contains(position.Id))
            .OrderBy(position => position.Name, NameOrder)
            .ThenBy(position => position.Id.Value)
            .Select(position => new OrgChartPositionDto(
                position.Id.Value,
                position.Name,
                PositionTree.NearestVisible(positions, visible, position.ReportsToId)?.Value,
                position.ExamFrequencyMonths,
                position.Archived,
                position.Version,
                canReadContract
                    ? holders[position.Id].OrderBy(holder => holder.Name, NameOrder).ThenBy(holder => holder.EmployeeId).ToList()
                    : null))
            .ToList();

        return new OrgChartDto(canReadContract, items);
    }
}
