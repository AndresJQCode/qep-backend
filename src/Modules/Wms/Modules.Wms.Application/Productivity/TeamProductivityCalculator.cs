using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>
/// Un turno del tenant como lo necesita la vista del supervisor (spec 2026-12-02 de productividad del supervisor §5.2): con la bodega donde inició,
/// el fin vigente y los minutos de extensión.
/// </summary>
public sealed record TeamProductivityShift(
    Guid Id,
    Guid MemberId,
    Guid WarehouseId,
    DateOnly BusinessDay,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    ShiftEndKind EndKind,
    DateTimeOffset? EndedAt,
    int ExtendedMinutes)
{
    /// <summary>§5.2 (D-4): <c>min(ended_at ?? ahora, cierre con tolerancia)</c>, nunca antes del inicio. Con el cierre automático apagado, un
    /// turno olvidado sumaría días enteros «trabajados» y se llevaría las tareas de los días siguientes.</summary>
    public DateTimeOffset EffectiveEnd(DateTimeOffset now, int graceMinutes)
    {
        var end = EndedAt ?? now;
        var closesAt = ShiftClosePolicy.ClosesAt(EndsAt, EndKind, graceMinutes);
        end = closesAt < end ? closesAt : end;
        return end < StartedAt ? StartedAt : end;
    }
}

/// <summary>Todo lo que el cálculo del equipo necesita, ya leído. <see cref="Shifts"/> son los de cualquier bodega con <c>business_day</c> en
/// <c>[From − 1, To]</c> y <see cref="ExtensionsByShift"/>, cuántas extensiones tiene cada turno (el que no tiene, no viene).</summary>
public sealed record TeamProductivityInput(
    Guid WarehouseId,
    DateOnly From,
    DateOnly To,
    TimeZoneInfo Zone,
    DateTimeOffset Now,
    int GraceMinutes,
    IReadOnlyList<ProductivityTask> Tasks,
    IReadOnlyList<TeamProductivityShift> Shifts,
    IReadOnlyDictionary<Guid, int> ExtensionsByShift,
    IReadOnlyList<ProductivityAvailabilityChange> Availability)
{
    /// <summary>§5.2: los turnos que suman tiempo, los iniciados en esta bodega con su día dentro del período.</summary>
    public IEnumerable<TeamProductivityShift> ShiftsHere => Shifts.Where(shift => InPeriod(shift) && shift.WarehouseId == WarehouseId);

    internal bool InPeriod(TeamProductivityShift shift) => shift.BusinessDay >= From && shift.BusinessDay <= To;
}

/// <summary>Lo calculado para una persona, todavía sin nombre ni si sigue activa.</summary>
public sealed record TeamOperatorComputation(
    Guid MemberId,
    TeamFiguresDto Figures,
    int SharedTasks,
    TeamShiftFiguresDto? Shift,
    int ShiftsElsewhere,
    IReadOnlyList<TeamTypeFiguresDto> ByType,
    IReadOnlyList<TeamProductivityTaskDto> Completed,
    bool CompletedTruncated)
{
    /// <summary>Si la consulta trajo algo de la persona: sin esto y sin nombre en el directorio, el detalle es 403 (§6.3).</summary>
    public bool HasData => Figures.TasksCompleted > 0 || Shift is not null || ShiftsElsewhere > 0;
}

public sealed record TeamProductivityComputation(TeamFiguresDto Totals, int UncreditedTasks, IReadOnlyList<TeamOperatorComputation> Operators);

/// <summary>
/// Spec 2026-12-02 (productividad del supervisor) §5: las cifras del equipo, puras. La acreditación y la duración son las de «Mi día»
/// (<see cref="ProductivityCalculator"/>, una sola regla); lo propio de aquí es el fin efectivo del turno, el tiempo del turno, el desglose por
/// tipo y los totales.
/// </summary>
public static class TeamProductivityCalculator
{
    /// <summary>§6.2: el detalle trae a lo sumo estas tareas, la más reciente primero.</summary>
    public const int ListLimit = 200;

    /// <summary>§7.5: la ventana del historial de disponibilidad, que abarca los tramos de las tareas <b>y</b> los turnos que suman tiempo.
    /// <c>null</c> si no hay ni unos ni otros.</summary>
    public static (DateTimeOffset Since, DateTimeOffset Until)? AvailabilityWindow(TeamProductivityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        List<(DateTimeOffset Since, DateTimeOffset Until)> windows =
            [.. input.ShiftsHere.Select(shift => (shift.StartedAt, shift.EffectiveEnd(input.Now, input.GraceMinutes)))];
        if (ProductivityCalculator.AvailabilityWindow(input.Tasks) is { } segments)
        {
            windows.Add(segments);
        }

        return windows.Count == 0 ? null : (windows.Min(window => window.Since), windows.Max(window => window.Until));
    }

    /// <summary>Con <paramref name="onlyMember"/> (el detalle) responde exactamente esa persona, también sin datos; sin él, la población de §5.3:
    /// quien tiene al menos una tarea acreditada o un turno iniciado en la bodega en el período.</summary>
    public static TeamProductivityComputation Compute(TeamProductivityInput input, Guid? onlyMember)
    {
        ArgumentNullException.ThrowIfNull(input);

        // El mismo fin efectivo decide el tiempo del turno y el día de una tarea (§5.3, «Turno abierto»).
        var shifts = input.Shifts
            .Select(shift => new ProductivityShift(
                shift.MemberId, shift.BusinessDay, shift.StartedAt, shift.EffectiveEnd(input.Now, input.GraceMinutes)))
            .ToList();
        var (credited, uncredited) = ProductivityCalculator.Credit(
            input.From, input.To, input.Zone, input.Now, input.Tasks, shifts, input.Availability, input.GraceMinutes);

        var tasksOf = credited.ToLookup(item => item.MemberId);
        var hereOf = input.ShiftsHere.ToLookup(shift => shift.MemberId);
        var elsewhereOf = input.Shifts
            .Where(shift => input.InPeriod(shift) && shift.WarehouseId != input.WarehouseId)
            .ToLookup(shift => shift.MemberId);
        var changesOf = input.Availability.ToLookup(change => change.MemberId);
        IEnumerable<Guid> population = onlyMember is { } member
            ? [member]
            : tasksOf.Select(group => group.Key).Union(hereOf.Select(group => group.Key));

        var operators = population
            .Select(id => Operator(id, [.. tasksOf[id]], ShiftFigures(input, [.. hereOf[id]], [.. changesOf[id]]), elsewhereOf[id].Count()))
            .ToList();
        return new TeamProductivityComputation(Figures(credited), uncredited, operators);
    }

    private static TeamOperatorComputation Operator(
        Guid member, List<ProductivityCalculator.CreditedTask> tasks, TeamShiftFiguresDto? shift, int shiftsElsewhere)
    {
        var tasksOfType = tasks.ToLookup(item => item.Task.Type);
        return new TeamOperatorComputation(
            member,
            Figures(tasks),
            tasks.Count(item => item.Shared),
            shift,
            shiftsElsewhere,
            [.. Enum.GetValues<WarehouseTaskType>().Select(type => new TeamTypeFiguresDto(type.ToString(), Figures([.. tasksOfType[type]])))],
            [
                .. tasks
                    .OrderByDescending(item => item.Task.CompletedAt)
                    .ThenByDescending(item => item.Task.TaskId)
                    .Take(ListLimit)
                    .Select(item => new TeamProductivityTaskDto(
                        item.Task.TaskId, item.Task.Number, item.Task.Type.ToString(), item.LineCount, item.Task.CompletedAt, item.Seconds, item.Shared)),
            ],
            tasks.Count > ListLimit);
    }

    private static TeamShiftFiguresDto? ShiftFigures(
        TeamProductivityInput input, List<TeamProductivityShift> shifts, List<ProductivityAvailabilityChange> changes)
    {
        if (shifts.Count == 0)
        {
            return null;
        }

        var stops = ProductivityCalculator.StoppedIntervals(changes);
        var pauses = ProductivityCalculator.StoppedIntervals(changes, onlyPaused: true);
        var worked = TimeSpan.Zero;
        var paused = TimeSpan.Zero;
        foreach (var shift in shifts)
        {
            var end = shift.EffectiveEnd(input.Now, input.GraceMinutes);
            worked += ProductivityCalculator.Worked(shift.StartedAt, end, stops);
            paused += end - shift.StartedAt - ProductivityCalculator.Worked(shift.StartedAt, end, pauses);
        }

        return new TeamShiftFiguresDto(
            shifts.Count,
            shifts.Count(shift => shift.EndedAt is null),
            Seconds(worked),
            Seconds(paused),
            shifts.Sum(shift => input.ExtensionsByShift.GetValueOrDefault(shift.Id)),
            shifts.Sum(shift => shift.ExtendedMinutes));
    }

    private static long Seconds(TimeSpan value) => (long)Math.Round(value.TotalSeconds, MidpointRounding.AwayFromZero);

    private static TeamFiguresDto Figures(List<ProductivityCalculator.CreditedTask> tasks)
    {
        var lines = tasks.Sum(item => item.LineCount);
        var seconds = tasks.Sum(item => item.Seconds);
        return new TeamFiguresDto(
            tasks.Count,
            lines,
            seconds,
            ProductivityCalculator.LinesPerHour(lines, seconds),
            ProductivityCalculator.AverageMinutes(tasks.Count, seconds));
    }
}
