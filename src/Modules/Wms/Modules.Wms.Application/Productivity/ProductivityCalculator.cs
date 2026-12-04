using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

/// <summary>Spec 2026-12-02 §6.1: el período que se pide. <c>period</c> ausente es <see cref="Today"/>.</summary>
public enum ProductivityPeriod
{
    Today,
    Week,
}

/// <summary>Un hecho de la historia de una tarea, sólo con lo que el cálculo necesita. <see cref="MemberId"/> nulo es el sistema.</summary>
public sealed record ProductivityTaskEvent(Guid Id, TaskEventKind Kind, Guid? MemberId, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt);

/// <summary>Una tarea <c>Done</c> de la bodega con su historia y el estado de cada línea.</summary>
public sealed record ProductivityTask(
    Guid TaskId,
    string Number,
    WarehouseTaskType Type,
    DateTimeOffset CompletedAt,
    IReadOnlyList<TaskLineStatus> Lines,
    IReadOnlyList<ProductivityTaskEvent> Events);

/// <summary>Un turno del operario: decide a qué día de negocio pertenece lo que terminó dentro de él (decisión 3).</summary>
public sealed record ProductivityShift(Guid MemberId, DateOnly BusinessDay, DateTimeOffset StartedAt, DateTimeOffset? EndedAt);

/// <summary>Un cambio del historial de disponibilidad de una persona.</summary>
public sealed record ProductivityAvailabilityChange(Guid MemberId, DateTimeOffset OccurredAt, OperatorAvailabilityState State);

/// <summary>Lo calculado para la persona: sus cifras, el promedio de la bodega (<c>null</c> con menos de 3 personas además de ella) y su
/// lista.</summary>
public sealed record ProductivityComputation(
    ProductivityFiguresDto Mine,
    ProductivityFiguresDto? WarehouseAverage,
    IReadOnlyList<ProductivityTaskDto> Completed,
    bool CompletedTruncated);

/// <summary>
/// Spec 2026-12-02 §4.4 y §4.5 (D-3, D-4): qué días cubre el período. «Hoy» es el <c>business_day</c> del turno abierto; si no hay, el del
/// último turno si terminó hoy (fecha local de su fin), para que «Ver mi día» a las 06:10 muestre la Noche que acaba de cerrar; si no, la
/// fecha local de ahora. «Semana» va del lunes de la semana de «Hoy» a «Hoy». La zona es la efectiva de la bodega (D-8).
/// </summary>
public static class ProductivityPeriods
{
    public static (DateOnly From, DateOnly To) Resolve(ProductivityPeriod period, ProductivityShift? latest, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        var localToday = LocalDate(now, zone);
        var today = latest switch
        {
            { EndedAt: null } open => open.BusinessDay,
            { EndedAt: { } endedAt } closed when LocalDate(endedAt, zone) == localToday => closed.BusinessDay,
            _ => localToday,
        };

        return period == ProductivityPeriod.Week ? (MondayOf(today), today) : (today, today);
    }

    internal static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    internal static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
}

/// <summary>
/// Spec 2026-12-02 §4 y §5.4: la productividad propia, pura (sin reloj ni base). Recibe las tareas cerradas de la bodega con su historia, los
/// turnos y el historial de disponibilidad de quienes las firmaron, y devuelve las cifras de la persona, la lista y el promedio.
/// <list type="bullet">
/// <item>Acreditación (D-1, D-2): una tarea es de quien firmó su <c>Completed</c> <b>y</b> trabajó al menos una línea de ella
/// (<c>LineConfirmed</c>, <c>LineTaken</c> o <c>LineShort</c> propio). El cierre del supervisor o del sistema no cuenta para nadie. Las
/// líneas <c>Short</c> cuentan.</item>
/// <item>Duración (§4.3, D-5): la suma de los tramos en que la persona la tuvo reclamada (de <c>Claimed</c>/<c>LeaseResumed</c> propio hasta el
/// primer hecho que se la quita), con las horas del hecho (<c>occurred_at</c>), menos lo que cayó en <c>Paused</c> u <c>OffShift</c>. Un tramo
/// al revés vale cero; los tramos que se solapan se unen antes de sumar y de descontar. Sin historial o sin señal no se descuenta nada.</item>
/// <item>Día (§4.4, D-3): el <c>business_day</c> del turno de la persona que contiene el cierre; fuera de todo turno, la fecha local.</item>
/// <item>Promedio (§4.8, D-6): quienes tienen al menos una tarea acreditada en el período, incluida la persona; tasas agregadas; con menos
/// de <see cref="AverageMinimumOthers"/> personas además de quien consulta, <c>null</c>; las tres cifras en múltiplos de
/// <see cref="AverageGranularity"/>.</item>
/// </list>
/// </summary>
public static class ProductivityCalculator
{
    /// <summary>§4.10: la lista trae a lo sumo estas tareas, la más reciente primero.</summary>
    public const int ListLimit = 100;

    /// <summary>§4.8 (D-6, decisión del owner 2026-12-02): personas con tareas acreditadas, <b>sin contar a quien consulta</b>, que exige el
    /// promedio. Con menos, quien consulta podría acercarse a las cifras de alguien en particular.</summary>
    public const int AverageMinimumOthers = 3;

    /// <summary>§4.8 (D-6): las tres cifras del promedio van en múltiplos de este valor, para que consultas repetidas (antes y después de
    /// que alguien cierre una tarea) no despejen las cifras de una persona. Las cifras propias no se redondean así.</summary>
    public const int AverageGranularity = 5;

    private static readonly HashSet<TaskEventKind> LineWork =
    [
        TaskEventKind.LineConfirmed,
        TaskEventKind.LineTaken,
        TaskEventKind.LineShort,
    ];

    // Lo que le quita la tarea a quien la tenía reclamada (§4.3). Un Claimed de otra persona también, y se mira aparte.
    private static readonly HashSet<TaskEventKind> SegmentEnds =
    [
        TaskEventKind.Unclaimed,
        TaskEventKind.LeaseExpired,
        TaskEventKind.NeedsRecovery,
        TaskEventKind.Assigned,
        TaskEventKind.Unassigned,
        TaskEventKind.Held,
        TaskEventKind.Completed,
        TaskEventKind.Cancelled,
    ];

    /// <summary>Los hechos que el cálculo mira: la lectura sólo trae estos (y así nunca materializa un tipo de un pod más nuevo).</summary>
    public static IReadOnlyList<TaskEventKind> RelevantKinds { get; } =
        [TaskEventKind.Claimed, TaskEventKind.LeaseResumed, .. LineWork, .. SegmentEnds];

    /// <summary>
    /// §5.3: la ventana del historial de disponibilidad que el cálculo necesita, del primer inicio de tramo (<c>Claimed</c>/<c>LeaseResumed</c>)
    /// al último hecho que cierra uno (los de §4.3, incluido un <c>Claimed</c>). Un <c>Assigned</c> o un <c>Held</c> anterior al reclamo no la
    /// estira. <c>null</c> si ninguna tarea tiene tramos: no hay nada que descontar.
    /// </summary>
    public static (DateTimeOffset Since, DateTimeOffset Until)? AvailabilityWindow(IReadOnlyList<ProductivityTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        var events = tasks.SelectMany(task => task.Events).ToList();
        var starts = events.Where(value => value.Kind is TaskEventKind.Claimed or TaskEventKind.LeaseResumed).ToList();
        var ends = events.Where(value => SegmentEnds.Contains(value.Kind) || value.Kind == TaskEventKind.Claimed).ToList();
        if (starts.Count == 0 || ends.Count == 0)
        {
            return null;
        }

        return (starts.Min(value => value.OccurredAt), ends.Max(value => value.OccurredAt));
    }

    public static ProductivityComputation Compute(
        Guid memberId,
        DateOnly from,
        DateOnly to,
        TimeZoneInfo zone,
        DateTimeOffset now,
        IReadOnlyList<ProductivityTask> tasks,
        IReadOnlyList<ProductivityShift> shifts,
        IReadOnlyList<ProductivityAvailabilityChange> availability,
        int graceMinutes)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(shifts);
        ArgumentNullException.ThrowIfNull(availability);

        var (credited, _) = Credit(from, to, zone, now, tasks, shifts, availability, graceMinutes);
        var mine = credited.Where(item => item.MemberId == memberId).ToList();
        var people = credited.Select(item => item.MemberId).Distinct().Count();
        var others = credited.Where(item => item.MemberId != memberId).Select(item => item.MemberId).Distinct().Count();
        var list = mine
            .OrderByDescending(item => item.Task.CompletedAt)
            .ThenByDescending(item => item.Task.TaskId)
            .Take(ListLimit)
            .Select(item => new ProductivityTaskDto(
                item.Task.TaskId, item.Task.Number, item.Task.Type.ToString(), item.LineCount, item.Task.CompletedAt, item.Seconds))
            .ToList();

        return new ProductivityComputation(
            Figures(mine, people: 1, granularity: 1),
            others >= AverageMinimumOthers ? Figures(credited, people, AverageGranularity) : null,
            list,
            mine.Count > ListLimit);
    }

    /// <summary>
    /// La acreditación, una sola para «Mi día» y para el equipo del supervisor (spec de productividad del supervisor §7.3): de quién es cada
    /// tarea, cuántas líneas, cuántos segundos y si la trabajó alguien más; sólo las del período. <c>Uncredited</c> son las que no son de nadie
    /// (las cerró el supervisor o el sistema), por la fecha local del cierre. Un turno con <c>EndedAt</c> nulo llega hasta
    /// <paramref name="now"/>; la vista del equipo los manda con su fin efectivo.
    /// </summary>
    internal static (List<CreditedTask> Credited, int Uncredited) Credit(
        DateOnly from,
        DateOnly to,
        TimeZoneInfo zone,
        DateTimeOffset now,
        IReadOnlyList<ProductivityTask> tasks,
        IReadOnlyList<ProductivityShift> shifts,
        IReadOnlyList<ProductivityAvailabilityChange> availability,
        int graceMinutes)
    {
        var shiftsOf = shifts
            .GroupBy(shift => shift.MemberId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(shift => shift.StartedAt).ToList());
        var stopsOf = availability
            .GroupBy(change => change.MemberId)
            .ToDictionary(group => group.Key, group => StoppedIntervals(group));

        var credited = new List<CreditedTask>();
        var uncredited = 0;
        foreach (var task in tasks)
        {
            var events = task.Events.OrderBy(value => value.RecordedAt).ThenBy(value => value.Kind).ThenBy(value => value.Id).ToList();
            if (CreditedTo(events) is not { } member)
            {
                var closedOn = ProductivityPeriods.LocalDate(task.CompletedAt, zone);
                uncredited += closedOn >= from && closedOn <= to ? 1 : 0;
                continue;
            }

            var day = BusinessDay(task.CompletedAt, shiftsOf.GetValueOrDefault(member) ?? [], zone, now, graceMinutes);
            if (day < from || day > to)
            {
                continue;
            }

            var lineCount = task.Lines.Count(status => status is TaskLineStatus.Done or TaskLineStatus.Short);
            var seconds = DurationSeconds(events, member, stopsOf.GetValueOrDefault(member) ?? []);
            var shared = events.Exists(value => LineWork.Contains(value.Kind) && value.MemberId is { } worker && worker != member);
            credited.Add(new CreditedTask(member, task, lineCount, seconds, shared));
        }

        return (credited, uncredited);
    }

    // D-1: quien firmó el cierre, si además trabajó una línea. El supervisor que cancela la última línea y el sistema no se acreditan.
    private static Guid? CreditedTo(List<ProductivityTaskEvent> events)
    {
        var completed = events.LastOrDefault(value => value.Kind == TaskEventKind.Completed);
        return completed?.MemberId is { } signer && events.Exists(value => LineWork.Contains(value.Kind) && value.MemberId == signer)
            ? signer
            : null;
    }

    // Tarjeta YH7rd6K2 (opción A, decisión del owner 2026-12-03): la tarea es del business_day del turno en el que se cerró. Si no cayó dentro de
    // ningún turno pero el turno abrió a lo sumo `graceMinutes` después (la ventana de inicio anticipado de D-3: el turno de las 00:00 que
    // el operario abre a las 23:50), cuenta como de ese turno; sin turno, la fecha local del cierre. La ventana toma el turno que abrió primero
    // después del cierre.
    private static DateOnly BusinessDay(
        DateTimeOffset completedAt, List<ProductivityShift> shifts, TimeZoneInfo zone, DateTimeOffset now, int graceMinutes)
    {
        var shift = shifts.Find(value => value.StartedAt <= completedAt && completedAt <= (value.EndedAt ?? now))
            ?? shifts.OrderBy(value => value.StartedAt)
                .FirstOrDefault(value => value.StartedAt > completedAt && value.StartedAt <= completedAt.AddMinutes(graceMinutes));
        return shift?.BusinessDay ?? ProductivityPeriods.LocalDate(completedAt, zone);
    }

    // Cada cambio a Paused u OffShift hasta el cambio siguiente (o sin fin). El primero puede ser anterior al tramo: es el estado heredado.
    // Con onlyPaused salen sólo las pausas: el tiempo en pausa de la vista del equipo.
    internal static List<(DateTimeOffset From, DateTimeOffset Until)> StoppedIntervals(
        IEnumerable<ProductivityAvailabilityChange> changes, bool onlyPaused = false)
    {
        var ordered = changes.OrderBy(change => change.OccurredAt).ToList();
        var stops = new List<(DateTimeOffset From, DateTimeOffset Until)>();
        for (var index = 0; index < ordered.Count; index++)
        {
            if (ordered[index].State == OperatorAvailabilityState.Paused
                || (!onlyPaused && ordered[index].State == OperatorAvailabilityState.OffShift))
            {
                var until = index + 1 < ordered.Count ? ordered[index + 1].OccurredAt : DateTimeOffset.MaxValue;
                stops.Add((ordered[index].OccurredAt, until));
            }
        }

        return stops;
    }

    private static long DurationSeconds(
        List<ProductivityTaskEvent> events, Guid member, List<(DateTimeOffset From, DateTimeOffset Until)> stops)
    {
        var total = TimeSpan.Zero;
        foreach (var (start, end) in Merge(Segments(events, member)))
        {
            total += Worked(start, end, stops);
        }

        return (long)Math.Round(total.TotalSeconds, MidpointRounding.AwayFromZero);
    }

    // Los tramos se arman en el orden del repo (recorded_at) pero se miden con occurred_at, así que pueden solaparse: un LeaseResumed con la
    // hora del celular anterior al LeaseExpired del servidor. Un tramo al revés (reloj del celular atrasado dentro de la tolerancia del
    // ledger) vale cero, nunca negativo, y no entra.
    private static List<(DateTimeOffset Start, DateTimeOffset End)> Segments(List<ProductivityTaskEvent> events, Guid member)
    {
        var segments = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        DateTimeOffset? openedAt = null;
        foreach (var value in events)
        {
            if (openedAt is not { } start)
            {
                if ((value.Kind is TaskEventKind.Claimed or TaskEventKind.LeaseResumed) && value.MemberId == member)
                {
                    openedAt = value.OccurredAt;
                }

                continue;
            }

            // Un Claimed propio con el tramo abierto es RenewClaim desde otro celular: no lo reinicia.
            var ends = SegmentEnds.Contains(value.Kind) || (value.Kind == TaskEventKind.Claimed && value.MemberId != member);
            if (ends)
            {
                if (value.OccurredAt > start)
                {
                    segments.Add((start, value.OccurredAt));
                }

                openedAt = null;
            }
        }

        return segments;
    }

    // Une los tramos que se solapan o se tocan, para no sumar dos veces el mismo minuto ni restar dos veces la misma pausa.
    private static List<(DateTimeOffset Start, DateTimeOffset End)> Merge(List<(DateTimeOffset Start, DateTimeOffset End)> segments)
    {
        var merged = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var segment in segments.OrderBy(value => value.Start))
        {
            if (merged.Count > 0 && segment.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, segment.End > last.End ? segment.End : last.End);
            }
            else
            {
                merged.Add(segment);
            }
        }

        return merged;
    }

    internal static TimeSpan Worked(DateTimeOffset start, DateTimeOffset end, List<(DateTimeOffset From, DateTimeOffset Until)> stops)
    {
        var worked = end - start;
        foreach (var (stopFrom, stopUntil) in stops)
        {
            var overlapStart = stopFrom > start ? stopFrom : start;
            var overlapEnd = stopUntil < end ? stopUntil : end;
            if (overlapEnd > overlapStart)
            {
                worked -= overlapEnd - overlapStart;
            }
        }

        return worked;
    }

    private static ProductivityFiguresDto Figures(List<CreditedTask> items, int people, int granularity)
    {
        var tasks = items.Count;
        var lines = items.Sum(item => item.LineCount);
        var seconds = items.Sum(item => item.Seconds);
        return new ProductivityFiguresDto(
            Round(people == 0 ? 0 : (decimal)tasks / people, granularity),
            LinesPerHour(lines, seconds, granularity),
            AverageMinutes(tasks, seconds, granularity));
    }

    internal static int LinesPerHour(int lines, long seconds, int granularity = 1) =>
        seconds == 0 ? 0 : Round(lines * 3600m / seconds, granularity);

    internal static int AverageMinutes(int tasks, long seconds, int granularity = 1) =>
        tasks == 0 ? 0 : Round(seconds / 60m / tasks, granularity);

    // Al múltiplo de granularity más cercano, con el valor sin redondear (no se redondea dos veces): 12,5 con 5 es 15.
    private static int Round(decimal value, int granularity) =>
        (int)(Math.Round(value / granularity, MidpointRounding.AwayFromZero) * granularity);

    /// <summary><c>Shared</c>: otra membresía también tiene un hecho de línea en la tarea.</summary>
    internal sealed record CreditedTask(Guid MemberId, ProductivityTask Task, int LineCount, long Seconds, bool Shared);
}
