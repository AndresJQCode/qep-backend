using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>§9 (D-3): el tope de tareas cerradas que una consulta lee en memoria. Es un objeto registrado y no una constante para que las pruebas lo
/// bajen; no es un ajuste de despliegue ni del tenant.</summary>
public sealed record TeamProductivityLimits(int MaxTasks = 10_000);

/// <summary>Lo que los dos handlers necesitan para responder y auditar: el período, la zona, la hora única de la petición y el cálculo.</summary>
public sealed record TeamProductivityReading(
    ResolvedTeamPeriod Period, TimeZoneInfo Zone, DateTimeOffset Now, TeamProductivityComputation Computed);

/// <summary>
/// Lo común del resumen y del detalle (spec de productividad del supervisor §7): período en la zona efectiva de la bodega, tope, lecturas y cálculo.
/// Quien llama ya autorizó y validó. Con un <c>memberId</c> todo se acota a esa persona (el tope también) y las cifras salen iguales a las del
/// resumen, porque ninguna depende de los demás. El número de consultas no depende de la gente ni de las tareas.
/// </summary>
public sealed class TeamProductivityReader(
    IWarehouseShiftScheduleRepository schedules,
    IOperatorShiftRepository operatorShifts,
    IWmsSettingsRepository settings,
    IProductivityReadQueries reads,
    ITenantClock tenantClock,
    BuildingBlocks.Application.IClock clock,
    TeamProductivityLimits limits)
{
    public async Task<TeamProductivityReading> ReadAsync(
        Guid tenantId, Guid warehouseId, TeamProductivityPeriodInput input, Guid? memberId, CancellationToken cancellationToken)
    {
        var schedule = await schedules.FindAsync(tenantId, warehouseId, cancellationToken);
        var zone = await ShiftZones.EffectiveAsync(tenantClock, tenantId, schedule, cancellationToken);
        var now = clock.UtcNow;
        var period = TeamProductivityPeriods.Resolve(input, now, zone);
        var grace = (await settings.FindAsync(tenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        var read = new TeamProductivityInput(
            warehouseId, period.From, period.To, zone, now, grace, [], [], new Dictionary<Guid, int>(), []);
        if (!period.ReadsNothing)
        {
            read = await FillAsync(read, tenantId, period, memberId, grace, cancellationToken);
        }

        return new TeamProductivityReading(period, zone, now, TeamProductivityCalculator.Compute(read, memberId));
    }

    private async Task<TeamProductivityInput> FillAsync(
        TeamProductivityInput read, Guid tenantId, ResolvedTeamPeriod period, Guid? memberId, int grace, CancellationToken cancellationToken)
    {
        // Tarjeta YH7rd6K2: una tarea cerrada en la ventana de inicio anticipado del primer turno del período es de ese turno, así que la lectura
        // empieza `2 × grace` antes (el turno abre hasta `grace` antes de su hora y el cierre cuenta hasta `grace` antes de abrir); y se leen los turnos del día siguiente al último para que lo cerrado justo antes de él no cuente en este período.
        var tasksSince = period.TasksSince.AddMinutes(-2 * grace);
        var shiftsTo = period.ShiftsTo.AddDays(1);

        // El conteo va antes de leer hechos: es lo que pesa (§9).
        var count = await reads.CountCompletedTasksAsync(
            tenantId, read.WarehouseId, tasksSince, period.TasksUntil, memberId, cancellationToken);
        if (count > limits.MaxTasks)
        {
            throw new WmsDomainException(
                WmsErrorCodes.ProductivityTooManyTasks, "Hay demasiadas tareas en el período. Escoge uno más corto.");
        }

        var tasks = await reads.ListCompletedTasksAsync(
            tenantId, read.WarehouseId, tasksSince, period.TasksUntil, memberId, cancellationToken);
        var shifts = await reads.ListTeamShiftsAsync(tenantId, memberId, period.ShiftsFrom, shiftsTo, cancellationToken);
        read = read with { Tasks = tasks, Shifts = shifts };

        var here = read.ShiftsHere.ToList();
        var extensions = await operatorShifts.ListExtensionsAsync(tenantId, [.. here.Select(shift => shift.Id)], cancellationToken);
        read = read with { ExtensionsByShift = extensions.ToDictionary(entry => entry.Key, entry => entry.Value.Count) };
        if (TeamProductivityCalculator.AvailabilityWindow(read) is not var (since, until))
        {
            return read;
        }

        var people = tasks
            .SelectMany(task => task.Events)
            .Where(value => value.Kind == TaskEventKind.Completed && value.MemberId is not null)
            .Select(value => value.MemberId!.Value)
            .Concat(here.Select(shift => shift.MemberId))
            .Distinct()
            .ToList();
        return read with
        {
            Availability = await reads.ListAvailabilityChangesAsync(tenantId, people, since, until, cancellationToken),
        };
    }
}
