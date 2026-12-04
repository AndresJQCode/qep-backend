using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>
/// Spec 2026-12-02 (productividad del supervisor) §5 y §11: el cálculo puro del equipo. Bogotá (UTC−5); el martes es 2026-12-01 y «ahora» es el
/// miércoles a las 12:00.
/// </summary>
public sealed class TeamProductivityCalculatorTests
{
    private const int Grace = 30;
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
    private static readonly DateOnly Monday = new(2026, 11, 30);
    private static readonly DateOnly Tuesday = new(2026, 12, 1);
    private static readonly DateOnly Wednesday = new(2026, 12, 2);
    private static readonly Guid Warehouse = Guid.CreateVersion7();
    private static readonly Guid Elsewhere = Guid.CreateVersion7();
    private static readonly Guid Ana = Guid.CreateVersion7();
    private static readonly Guid Beto = Guid.CreateVersion7();
    private static readonly Guid Supervisor = Guid.CreateVersion7();
    private static readonly TeamFiguresDto Zeros = new(0, 0, 0, 0, 0);

    private static DateTimeOffset At(int hour, int minute, int day = 1) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(-5));

    private static ProductivityTaskEvent E(TaskEventKind kind, Guid? member, DateTimeOffset at) => new(Guid.CreateVersion7(), kind, member, at, at);

    private static ProductivityTask Closed(
        DateTimeOffset completedAt, WarehouseTaskType type, IReadOnlyList<TaskLineStatus> lines, params ProductivityTaskEvent[] events) =>
        new(Guid.CreateVersion7(), $"T-{completedAt:HHmm}", type, completedAt, lines, events);

    private static ProductivityTask Worked(
        Guid member, DateTimeOffset claimedAt, DateTimeOffset doneAt, int lines = 1, WarehouseTaskType type = WarehouseTaskType.Putaway) =>
        Closed(
            doneAt,
            type,
            [.. Enumerable.Repeat(TaskLineStatus.Done, lines)],
            E(TaskEventKind.Claimed, member, claimedAt),
            E(TaskEventKind.LineConfirmed, member, doneAt),
            E(TaskEventKind.Completed, member, doneAt));

    private static TeamProductivityShift Shift(
        Guid member,
        DateTimeOffset startedAt,
        DateTimeOffset endsAt,
        DateTimeOffset? endedAt,
        DateOnly? day = null,
        Guid? warehouse = null,
        int extendedMinutes = 0,
        ShiftEndKind kind = ShiftEndKind.Schedule) =>
        new(Guid.CreateVersion7(), member, warehouse ?? Warehouse, day ?? Tuesday, startedAt, endsAt, kind, endedAt, extendedMinutes);

    private static ProductivityAvailabilityChange State(Guid member, DateTimeOffset at, OperatorAvailabilityState state) => new(member, at, state);

    private static TeamProductivityInput Input(
        IReadOnlyList<ProductivityTask>? tasks = null,
        IReadOnlyList<TeamProductivityShift>? shifts = null,
        IReadOnlyList<ProductivityAvailabilityChange>? availability = null,
        IReadOnlyDictionary<Guid, int>? extensions = null,
        DateOnly? from = null,
        DateOnly? to = null,
        DateTimeOffset? now = null) =>
        new(
            Warehouse,
            from ?? Tuesday,
            to ?? from ?? Tuesday,
            Bogota,
            now ?? At(12, 0, 2),
            Grace,
            tasks ?? [],
            shifts ?? [],
            extensions ?? new Dictionary<Guid, int>(),
            availability ?? []);

    private static TeamOperatorComputation Of(TeamProductivityInput input, Guid member) =>
        Assert.Single(TeamProductivityCalculator.Compute(input, null).Operators, item => item.MemberId == member);

    [Fact]
    public void TheTeamAndMyDayAgree()
    {
        ProductivityTask[] tasks =
        [
            Worked(Ana, At(10, 0), At(10, 9), lines: 3),
            Worked(Ana, At(11, 0), At(11, 30)),
            Worked(Beto, At(10, 0), At(10, 50), lines: 9),
            // La Noche del martes: termina el miércoles y es del martes en las dos vistas.
            Worked(Beto, At(1, 20, 2), At(1, 30, 2)),
        ];
        TeamProductivityShift[] shifts =
        [
            Shift(Ana, At(8, 0), At(16, 0), At(16, 0)),
            Shift(Beto, At(22, 0), At(6, 0, 2), At(6, 0, 2)),
        ];
        ProductivityAvailabilityChange[] availability =
        [
            State(Ana, At(8, 0), OperatorAvailabilityState.Available),
            State(Ana, At(11, 10), OperatorAvailabilityState.Paused),
            State(Ana, At(11, 20), OperatorAvailabilityState.Available),
        ];
        var team = Input(tasks, shifts, availability);

        foreach (var member in new[] { Ana, Beto })
        {
            var mine = ProductivityCalculator.Compute(
                member,
                Tuesday,
                Tuesday,
                Bogota,
                At(12, 0, 2),
                tasks,
                [.. shifts.Select(shift => new ProductivityShift(shift.MemberId, shift.BusinessDay, shift.StartedAt, shift.EndedAt))],
                availability,
                Grace);
            var row = Of(team, member);
            Assert.Equal(2, mine.Mine.TasksCompleted);
            Assert.Equal(mine.Mine, new ProductivityFiguresDto(row.Figures.TasksCompleted, row.Figures.LinesPerHour, row.Figures.AvgTaskMinutes));
            Assert.Equal(
                mine.Completed.Select(item => (item.TaskId, item.LineCount, item.DurationSeconds)),
                row.Completed.Select(item => (item.TaskId, item.LineCount, item.DurationSeconds)));
        }
    }

    [Fact]
    public void TotalsAreAggregatedRates()
    {
        var input = Input([Worked(Ana, At(10, 0), At(10, 10)), Worked(Beto, At(10, 0), At(10, 50), lines: 9)]);

        // 10 líneas en 60 min = 10 por hora; el promedio de 6 y 11 sería otro. 60 min / 2 tareas = 30.
        Assert.Equal(new TeamFiguresDto(2, 10, 3600, 10, 30), TeamProductivityCalculator.Compute(input, null).Totals);
        Assert.Equal(new TeamFiguresDto(1, 1, 600, 6, 10), Of(input, Ana).Figures);
        Assert.Equal(new TeamFiguresDto(1, 9, 3000, 11, 50), Of(input, Beto).Figures);
    }

    [Fact]
    public void ASupervisorOrSystemCloseIsUncreditedByItsLocalDate()
    {
        static ProductivityTask CloseBy(Guid? signer, DateTimeOffset at) => Closed(
            at,
            WarehouseTaskType.Move,
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Ana, at.AddMinutes(-10)),
            E(TaskEventKind.LineConfirmed, Ana, at.AddMinutes(-5)),
            E(TaskEventKind.Completed, signer, at));

        var result = TeamProductivityCalculator.Compute(
            Input([CloseBy(Supervisor, At(10, 20)), CloseBy(null, At(23, 50)), CloseBy(Supervisor, At(0, 10, 2))]), null);

        Assert.Equal(2, result.UncreditedTasks);
        Assert.Empty(result.Operators);
        Assert.Equal(Zeros, result.Totals);
    }

    [Fact]
    public void AReassignedTaskGoesWholeToWhoClosedItAndIsMarkedShared()
    {
        var task = Closed(
            At(10, 30),
            WarehouseTaskType.Pick,
            [TaskLineStatus.Done, TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Ana, At(9, 0)),
            E(TaskEventKind.LineTaken, Ana, At(9, 5)),
            E(TaskEventKind.Assigned, Supervisor, At(9, 10)),
            E(TaskEventKind.Claimed, Beto, At(10, 20)),
            E(TaskEventKind.LineConfirmed, Beto, At(10, 30)),
            E(TaskEventKind.Completed, Beto, At(10, 30)));

        var result = TeamProductivityCalculator.Compute(Input([task, Worked(Beto, At(11, 0), At(11, 10))]), null);

        var beto = Assert.Single(result.Operators);
        Assert.Equal(Beto, beto.MemberId);
        Assert.Equal((2, 3, 1200L, 1), (beto.Figures.TasksCompleted, beto.Figures.LineCount, beto.Figures.TaskSeconds, beto.SharedTasks));
        Assert.Equal([false, true], beto.Completed.Select(item => item.Shared));
    }

    [Fact]
    public void ShortLinesAndPackCount()
    {
        var shortTask = Closed(
            At(10, 10),
            WarehouseTaskType.Replenish,
            [TaskLineStatus.Short],
            E(TaskEventKind.Claimed, Ana, At(10, 0)),
            E(TaskEventKind.LineShort, Ana, At(10, 10)),
            E(TaskEventKind.Completed, Ana, At(10, 10)));

        var ana = Of(Input([shortTask, Worked(Ana, At(11, 0), At(11, 5), lines: 2, type: WarehouseTaskType.Pack)]), Ana);

        Assert.Equal((2, 3), (ana.Figures.TasksCompleted, ana.Figures.LineCount));
        Assert.Equal(1, ana.ByType.Single(item => item.Type == "Pack").Figures.TasksCompleted);
    }

    [Fact]
    public void ByTypeHasEveryTypeInEnumOrderAlsoAtZero()
    {
        var ana = Of(Input([Worked(Ana, At(10, 0), At(10, 10), type: WarehouseTaskType.Stage)]), Ana);

        Assert.Equal(
            ["Move", "Count", "Putaway", "Replenish", "Pick", "Pack", "Stage", "Exchange", "CrossDock"],
            ana.ByType.Select(item => item.Type));
        Assert.Equal(new TeamFiguresDto(1, 1, 600, 6, 10), ana.ByType[6].Figures);
        Assert.All(ana.ByType.Where(item => item.Type != "Stage"), item => Assert.Equal(Zeros, item.Figures));
    }

    [Fact]
    public void ANightShiftGoesWholeToItsBusinessDay()
    {
        TeamProductivityShift[] shifts = [Shift(Ana, At(22, 0), At(6, 0, 2), At(6, 0, 2))];
        ProductivityTask[] tasks = [Worked(Ana, At(1, 20, 2), At(1, 30, 2))];

        var tuesday = Of(Input(tasks, shifts), Ana);
        var wednesday = TeamProductivityCalculator.Compute(Input(tasks, shifts, from: Wednesday), null);

        Assert.Equal((1, 8 * 3600L), (tuesday.Figures.TasksCompleted, tuesday.Shift!.WorkedSeconds));
        // El turno de from − 1 sólo sirve para excluir: no suma tiempo ni mete a la persona.
        Assert.Empty(wednesday.Operators);
        Assert.Equal(0, wednesday.UncreditedTasks);
    }

    [Fact]
    public void WorkedTimeDiscountsPausesInsideAcrossAndInherited()
    {
        ProductivityAvailabilityChange[] availability =
        [
            // Heredada de antes del turno hasta las 08:10; adentro 10:00–10:20; a caballo del fin 15:50–16:30.
            State(Ana, At(7, 0), OperatorAvailabilityState.Paused),
            State(Ana, At(8, 10), OperatorAvailabilityState.Available),
            State(Ana, At(10, 0), OperatorAvailabilityState.Paused),
            State(Ana, At(10, 20), OperatorAvailabilityState.Available),
            State(Ana, At(15, 50), OperatorAvailabilityState.Paused),
            State(Ana, At(16, 30), OperatorAvailabilityState.OffShift),
        ];

        var shift = Of(Input(shifts: [Shift(Ana, At(8, 0), At(16, 0), At(16, 0))], availability: availability), Ana).Shift!;

        Assert.Equal((8 * 3600L) - (40 * 60L), shift.WorkedSeconds);
        Assert.Equal(40 * 60L, shift.PausedSeconds);
        Assert.Equal((1, 0), (shift.Shifts, shift.OpenShifts));
    }

    [Fact]
    public void OffShiftInsideAShiftIsNeitherWorkedNorPaused()
    {
        ProductivityAvailabilityChange[] availability =
        [
            State(Ana, At(8, 0), OperatorAvailabilityState.Available),
            State(Ana, At(15, 0), OperatorAvailabilityState.OffShift),
        ];

        var shift = Of(Input(shifts: [Shift(Ana, At(8, 0), At(16, 0), At(16, 0))], availability: availability), Ana).Shift!;

        Assert.Equal((7 * 3600L, 0L), (shift.WorkedSeconds, shift.PausedSeconds));
    }

    [Fact]
    public void AnOpenShiftCountsUntilNow()
    {
        var shift = Of(Input(shifts: [Shift(Ana, At(8, 0), At(16, 0), null)], now: At(10, 30)), Ana).Shift!;

        Assert.Equal((1, 1, 9000L), (shift.Shifts, shift.OpenShifts, shift.WorkedSeconds));
    }

    [Fact]
    public void AForgottenShiftStopsAtItsCloseAlsoForTheDayOfATask()
    {
        // Turno del lunes 08:00–16:00 que nadie cerró; «ahora» es el miércoles. Cierra a las 16:30 (tolerancia), y la tarea del martes es del
        // martes.
        TeamProductivityShift[] shifts = [Shift(Ana, At(8, 0).AddDays(-1), At(16, 0).AddDays(-1), null, day: Monday)];
        ProductivityTask[] tasks = [Worked(Ana, At(10, 0), At(10, 10))];

        var monday = Of(Input(tasks, shifts, from: Monday), Ana);
        var tuesday = Of(Input(tasks, shifts), Ana);

        Assert.Equal((0, 1, (8 * 3600L) + 1800L), (monday.Figures.TasksCompleted, monday.Shift!.OpenShifts, monday.Shift.WorkedSeconds));
        Assert.Equal(1, tuesday.Figures.TasksCompleted);
        Assert.Null(tuesday.Shift);
    }

    [Fact]
    public void ALateManualCloseAndAMaxDurationShiftAreCappedToo()
    {
        var input = Input(shifts:
        [
            Shift(Ana, At(8, 0), At(16, 0), At(19, 0)),
            Shift(Beto, At(8, 0), At(18, 0), At(19, 0), kind: ShiftEndKind.MaxDuration),
        ]);

        Assert.Equal((8 * 3600L) + 1800L, Of(input, Ana).Shift!.WorkedSeconds);
        Assert.Equal(10 * 3600L, Of(input, Beto).Shift!.WorkedSeconds);
    }

    [Fact]
    public void ExtensionsAreCountedWithTheirGrantedMinutes()
    {
        var extended = Shift(Ana, At(8, 0), At(18, 0), At(17, 0), extendedMinutes: 120);
        var plain = Shift(Ana, At(8, 0, 2), At(16, 0, 2), At(9, 0, 2), day: Wednesday);

        var shift = Of(
            Input(shifts: [extended, plain], extensions: new Dictionary<Guid, int> { [extended.Id] = 2 }, to: Wednesday), Ana).Shift!;

        Assert.Equal((2, 2, 120, 10 * 3600L), (shift.Shifts, shift.Extensions, shift.ExtendedMinutes, shift.WorkedSeconds));
    }

    [Fact]
    public void AShiftStartedElsewhereIsOnlyCounted()
    {
        TeamProductivityShift[] shifts =
        [
            Shift(Ana, At(8, 0), At(16, 0), At(16, 0), warehouse: Elsewhere),
            Shift(Beto, At(8, 0), At(16, 0), At(16, 0), warehouse: Elsewhere),
        ];

        var result = TeamProductivityCalculator.Compute(Input([Worked(Ana, At(10, 0), At(10, 10))], shifts), null);

        // Beto no tiene tareas ni turno aquí: no está en la población.
        var ana = Assert.Single(result.Operators);
        Assert.Equal((Ana, 1, 1), (ana.MemberId, ana.Figures.TasksCompleted, ana.ShiftsElsewhere));
        Assert.Null(ana.Shift);
    }

    [Fact]
    public void WithoutShiftsTheShiftIsNullAndTheTasksStillCount()
    {
        var ana = Of(Input([Worked(Ana, At(10, 0), At(10, 10))]), Ana);

        Assert.Null(ana.Shift);
        Assert.Equal((1, 0), (ana.Figures.TasksCompleted, ana.ShiftsElsewhere));
    }

    [Fact]
    public void SomeoneOnShiftWithoutTasksIsListedWithZeros()
    {
        var ana = Of(Input(shifts: [Shift(Ana, At(8, 0), At(16, 0), At(16, 0))]), Ana);

        Assert.Equal(Zeros, ana.Figures);
        Assert.Equal((9, 8 * 3600L), (ana.ByType.Count, ana.Shift!.WorkedSeconds));
    }

    [Fact]
    public void TheListIsNewestFirstAndCutAtTwoHundred()
    {
        var tasks = Enumerable.Range(0, 201)
            .Select(index => Worked(Ana, At(8, 0).AddMinutes(index), At(8, 0).AddMinutes(index).AddSeconds(30)))
            .ToList();

        var ana = Of(Input(tasks), Ana);

        Assert.Equal((201, 200, true), (ana.Figures.TasksCompleted, ana.Completed.Count, ana.CompletedTruncated));
        Assert.Equal((tasks[^1].TaskId, tasks[1].TaskId), (ana.Completed[0].TaskId, ana.Completed[^1].TaskId));
        Assert.False(Of(Input([.. tasks.Skip(1)]), Ana).CompletedTruncated);
    }

    [Fact]
    public void AskingForOnePersonReturnsExactlyThatPerson()
    {
        var input = Input([Worked(Ana, At(10, 0), At(10, 10)), Worked(Beto, At(10, 0), At(10, 10))]);

        Assert.Equal(Ana, Assert.Single(TeamProductivityCalculator.Compute(input, Ana).Operators).MemberId);
        var nobody = Assert.Single(TeamProductivityCalculator.Compute(input, Supervisor).Operators);
        Assert.Equal((Supervisor, Zeros, 0, 9), (nobody.MemberId, nobody.Figures, nobody.ShiftsElsewhere, nobody.ByType.Count));
        Assert.Null(nobody.Shift);
        Assert.False(nobody.HasData);
    }

    [Fact]
    public void TheAvailabilityWindowCoversSegmentsAndShifts()
    {
        var shift = Shift(Ana, At(8, 0), At(16, 0), null);
        var yesterday = Shift(Ana, At(8, 0).AddDays(-1), At(16, 0).AddDays(-1), At(16, 0).AddDays(-1), day: Monday);
        var elsewhere = Shift(Ana, At(5, 0), At(7, 0), At(7, 0), warehouse: Elsewhere);

        Assert.Equal(
            (At(8, 0), At(17, 30)),
            TeamProductivityCalculator.AvailabilityWindow(Input([Worked(Beto, At(17, 0), At(17, 30))], [shift, yesterday, elsewhere])));
        Assert.Equal((At(8, 0), At(16, 30)), TeamProductivityCalculator.AvailabilityWindow(Input(shifts: [shift])));
        Assert.Null(TeamProductivityCalculator.AvailabilityWindow(Input(shifts: [yesterday, elsewhere])));
    }

    [Fact]
    public void OperatorsAreOrderedByNameIgnoringCaseWithNullsLast()
    {
        var people = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).Order().ToList();
        string?[] names = [null, "beto", "Ana", null, "Beto"];
        var rows = people.Select((id, index) => new TeamOperatorDto(id, names[index], true, Zeros, 0, null, 0, [])).Reverse();

        Assert.Equal([people[2], people[1], people[4], people[0], people[3]], TeamOperatorDto.InOrder(rows).Select(row => row.MemberId));
    }
}
