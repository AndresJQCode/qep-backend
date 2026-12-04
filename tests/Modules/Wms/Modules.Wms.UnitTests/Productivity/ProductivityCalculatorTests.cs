using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>
/// Spec 2026-12-02 («Mi día») §4 y §9.1: el cálculo puro de la productividad propia, sin base ni reloj. Bogotá (UTC−5, sin horario de verano);
/// el martes es 2026-12-01.
/// </summary>
public sealed class ProductivityCalculatorTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
    private static readonly DateOnly Monday = new(2026, 11, 30);
    private static readonly DateOnly Tuesday = new(2026, 12, 1);
    private static readonly DateOnly Wednesday = new(2026, 12, 2);
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();
    private static readonly Guid Third = Guid.CreateVersion7();
    private static readonly Guid Fourth = Guid.CreateVersion7();
    private static readonly Guid Supervisor = Guid.CreateVersion7();

    /// <summary>Hora de Bogotá del día <paramref name="day"/> de diciembre de 2026 (el 1 es martes).</summary>
    private static DateTimeOffset At(int hour, int minute, int day = 1) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(-5));

    private static ProductivityTaskEvent E(TaskEventKind kind, Guid? member, DateTimeOffset at, DateTimeOffset? recordedAt = null) =>
        new(Guid.CreateVersion7(), kind, member, at, recordedAt ?? at);

    private static ProductivityTask Task(DateTimeOffset completedAt, IReadOnlyList<TaskLineStatus> lines, params ProductivityTaskEvent[] events) =>
        new(Guid.CreateVersion7(), $"T-{completedAt:HHmm}", WarehouseTaskType.Putaway, completedAt, lines, events);

    /// <summary>Una tarea de una línea que <paramref name="member"/> reclama y confirma sin interrupciones.</summary>
    private static ProductivityTask Worked(Guid member, DateTimeOffset claimedAt, DateTimeOffset doneAt, int lines = 1) =>
        Task(
            doneAt,
            [.. Enumerable.Repeat(TaskLineStatus.Done, lines)],
            E(TaskEventKind.Claimed, member, claimedAt),
            E(TaskEventKind.LineConfirmed, member, doneAt),
            E(TaskEventKind.Completed, member, doneAt));

    private static ProductivityComputation Run(
        IReadOnlyList<ProductivityTask> tasks,
        IReadOnlyList<ProductivityShift>? shifts = null,
        IReadOnlyList<ProductivityAvailabilityChange>? availability = null,
        DateOnly? from = null,
        DateOnly? to = null,
        Guid? member = null,
        int graceMinutes = 30) =>
        ProductivityCalculator.Compute(
            member ?? Me, from ?? Tuesday, to ?? from ?? Tuesday, Bogota, At(23, 59, 2), tasks, shifts ?? [], availability ?? [], graceMinutes);

    private static long OnlyDuration(ProductivityComputation result) => Assert.Single(result.Completed).DurationSeconds;

    [Fact]
    public void ATaskClosedInTheEarlyStartWindowOfAMidnightShiftCountsOnTheShiftDay()
    {
        // Tarjeta YH7rd6K2 (opción A, owner 2026-12-03): el turno del miércoles abrió a las 00:00; la tarea se cerró el martes 23:45, 15 min antes
        // (tolerancia 30). Es del miércoles.
        var task = Worked(Me, At(23, 40), At(23, 45));
        var wednesdayShift = new ProductivityShift(Me, Wednesday, At(0, 0, 2), At(8, 0, 2));

        Assert.Equal(1, Run([task], [wednesdayShift], from: Wednesday).Mine.TasksCompleted);
        Assert.Equal(0, Run([task], [wednesdayShift], from: Tuesday).Mine.TasksCompleted);
    }

    [Fact]
    public void ATaskClosedBeforeAShiftOpenedEarlyCountsOnTheShiftDay()
    {
        // Turno programado 00:15 abierto a las 23:45 (30 min antes); la tarea se cerró a las 23:20, 25 min antes de la apertura real.
        var task = Worked(Me, At(23, 15), At(23, 20));
        var shift = new ProductivityShift(Me, Wednesday, At(23, 45), At(8, 0, 2));

        Assert.Equal(1, Run([task], [shift], from: Wednesday).Mine.TasksCompleted);
        Assert.Equal(0, Run([task], [shift], from: Tuesday).Mine.TasksCompleted);
    }

    [Fact]
    public void ATaskClosedBeforeTheEarlyStartWindowKeepsItsCalendarDay()
    {
        var task = Worked(Me, At(23, 20), At(23, 25));
        var wednesdayShift = new ProductivityShift(Me, Wednesday, At(0, 0, 2), At(8, 0, 2));

        Assert.Equal(1, Run([task], [wednesdayShift], from: Tuesday).Mine.TasksCompleted);
        Assert.Equal(0, Run([task], [wednesdayShift], from: Wednesday).Mine.TasksCompleted);
        // Con tolerancia 0 no hay ventana: ni 15 min antes.
        Assert.Equal(1, Run([Worked(Me, At(23, 40), At(23, 45))], [wednesdayShift], from: Tuesday, graceMinutes: 0).Mine.TasksCompleted);
    }

    [Fact]
    public void ATaskInsideAShiftKeepsThatShiftEvenIfAnotherOneStartsSoon()
    {
        var task = Worked(Me, At(23, 40), At(23, 45));
        var night = new ProductivityShift(Me, Tuesday, At(22, 0), At(6, 0, 2));
        var midnight = new ProductivityShift(Me, Wednesday, At(0, 0, 2), At(8, 0, 2));

        Assert.Equal(1, Run([task], [night, midnight], from: Tuesday).Mine.TasksCompleted);
        Assert.Equal(0, Run([task], [night, midnight], from: Wednesday).Mine.TasksCompleted);
    }

    [Fact]
    public void ATaskClosedByItsOperatorCounts()
    {
        var task = Worked(Me, At(10, 0), At(10, 9));

        var result = Run([task]);

        // 1 línea en 9 min = 6,67 líneas por hora.
        Assert.Equal(new ProductivityFiguresDto(1, 7, 9), result.Mine);
        var item = Assert.Single(result.Completed);
        Assert.Equal((task.TaskId, task.Number, "Putaway", 1, At(10, 9), 540L), (item.TaskId, item.Number, item.Type, item.LineCount, item.CompletedAt, item.DurationSeconds));
        Assert.False(result.CompletedTruncated);
    }

    [Fact]
    public void TheSupervisorClosingTheLastLineCreditsNobody()
    {
        var task = Task(
            At(10, 20),
            [TaskLineStatus.Done, TaskLineStatus.Short],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 5)),
            E(TaskEventKind.LineCancelled, Supervisor, At(10, 20)),
            E(TaskEventKind.Completed, Supervisor, At(10, 20)));

        Assert.Empty(Run([task]).Completed);
        Assert.Empty(Run([task], member: Supervisor).Completed);
    }

    [Fact]
    public void ASystemCloseCreditsNobody()
    {
        var task = Task(
            At(10, 20),
            [TaskLineStatus.Short],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineTaken, Me, At(10, 5)),
            E(TaskEventKind.Completed, null, At(10, 20)));

        var result = Run([task]);

        Assert.Equal(new ProductivityFiguresDto(0, 0, 0), result.Mine);
        Assert.Empty(result.Completed);
    }

    [Fact]
    public void ADoneTaskWithShortLinesCounts()
    {
        var task = Task(
            At(10, 10),
            [TaskLineStatus.Short],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineShort, Me, At(10, 10)),
            E(TaskEventKind.Completed, Me, At(10, 10)));

        var item = Assert.Single(Run([task]).Completed);

        Assert.Equal((1, 600L), (item.LineCount, item.DurationSeconds));
    }

    [Fact]
    public void LineCountIsDoneAndShortLines()
    {
        var task = Task(
            At(10, 10),
            [TaskLineStatus.Done, TaskLineStatus.Short, TaskLineStatus.Cancelled, TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 5)),
            E(TaskEventKind.Completed, Me, At(10, 10)));

        Assert.Equal(3, Assert.Single(Run([task]).Completed).LineCount);
    }

    [Fact]
    public void APickLineCountsOnce()
    {
        var task = Task(
            At(10, 10),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineTaken, Me, At(10, 4)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 10)),
            E(TaskEventKind.Completed, Me, At(10, 10)));

        Assert.Equal(1, Assert.Single(Run([task]).Completed).LineCount);
    }

    [Fact]
    public void WaitsBetweenTasksDoNotCount()
    {
        var result = Run([Worked(Me, At(10, 0), At(10, 10)), Worked(Me, At(10, 30), At(10, 40))]);

        // 2 líneas en 20 min de trabajo: los 20 min de espera entre tareas no cuentan.
        Assert.Equal(new ProductivityFiguresDto(2, 6, 10), result.Mine);
        Assert.All(result.Completed, item => Assert.Equal(600L, item.DurationSeconds));
    }

    [Fact]
    public void ALeaseExpiryEndsTheSegmentAndALateResumeStartsAnother()
    {
        var task = Task(
            At(10, 55),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LeaseExpired, null, At(10, 20)),
            E(TaskEventKind.LeaseResumed, Me, At(10, 50)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 55)),
            E(TaskEventKind.Completed, Me, At(10, 55)));

        Assert.Equal(25 * 60L, OnlyDuration(Run([task])));
    }

    /// <summary>El barrido vence el reclamo a las 10:15 (hora del servidor) y el celular lo retoma con un escaneo de las 10:05 (su hora),
    /// guardado después: los tramos [10:00, 10:15] y [10:05, 10:08] se solapan y se cuentan una vez.</summary>
    private static ProductivityTask ResumedBeforeTheExpiry() =>
        Task(
            At(10, 8),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LeaseExpired, null, At(10, 15)),
            E(TaskEventKind.LeaseResumed, Me, At(10, 5), recordedAt: At(10, 16)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 8), recordedAt: At(10, 16).AddSeconds(1)),
            E(TaskEventKind.Completed, Me, At(10, 8), recordedAt: At(10, 16).AddSeconds(2)));

    [Fact]
    public void OverlappingSegmentsAreCountedOnce() =>
        Assert.Equal(15 * 60L, OnlyDuration(Run([ResumedBeforeTheExpiry()])));

    [Fact]
    public void APauseOverTwoOverlappingSegmentsIsDiscountedOnce()
    {
        ProductivityAvailabilityChange[] availability =
        [
            new(Me, At(8, 0), OperatorAvailabilityState.Available),
            new(Me, At(10, 6), OperatorAvailabilityState.Paused),
            new(Me, At(10, 7), OperatorAvailabilityState.Available),
        ];

        // [10:00, 10:15] menos el minuto de pausa, que cae en los dos tramos y se resta una vez.
        Assert.Equal(14 * 60L, OnlyDuration(Run([ResumedBeforeTheExpiry()], availability: availability)));
    }

    [Fact]
    public void APauseSpanningTwoSeparateSegmentsIsDiscountedFromEach()
    {
        var task = Task(
            At(10, 30),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.Unclaimed, Me, At(10, 10)),
            E(TaskEventKind.Claimed, Me, At(10, 20)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 30)),
            E(TaskEventKind.Completed, Me, At(10, 30)));
        ProductivityAvailabilityChange[] availability =
        [
            new(Me, At(10, 5), OperatorAvailabilityState.Paused),
            new(Me, At(10, 25), OperatorAvailabilityState.Available),
        ];

        // Tramos de 10 min cada uno; la pausa 10:05–10:25 se come 5 de cada uno y nada de la espera entre ellos.
        Assert.Equal(10 * 60L, OnlyDuration(Run([task], availability: availability)));
    }

    [Fact]
    public void NeedsRecoveryEndsTheSegment()
    {
        var task = Task(
            At(11, 10),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineTaken, Me, At(10, 5)),
            E(TaskEventKind.NeedsRecovery, null, At(10, 20)),
            E(TaskEventKind.Claimed, Me, At(11, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(11, 10)),
            E(TaskEventKind.Completed, Me, At(11, 10)));

        Assert.Equal(30 * 60L, OnlyDuration(Run([task])));
    }

    [Fact]
    public void ReassigningEndsTheSegment()
    {
        var task = Task(
            At(10, 30),
            [TaskLineStatus.Done, TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(9, 0)),
            E(TaskEventKind.Assigned, Supervisor, At(9, 10)),
            E(TaskEventKind.Claimed, Other, At(9, 15)),
            E(TaskEventKind.LineConfirmed, Other, At(9, 20)),
            E(TaskEventKind.Assigned, Supervisor, At(10, 10)),
            E(TaskEventKind.Claimed, Me, At(10, 20)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 30)),
            E(TaskEventKind.Completed, Me, At(10, 30)));

        // Mis dos tramos: 9:00–9:10 y 10:20–10:30. Los 55 min en que la tuvo el otro no son míos.
        Assert.Equal(20 * 60L, OnlyDuration(Run([task])));
    }

    [Fact]
    public void AClaimByAnotherEndsTheSegment()
    {
        var task = Task(
            At(10, 45),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.Claimed, Other, At(10, 15)),
            E(TaskEventKind.Unclaimed, Other, At(10, 20)),
            E(TaskEventKind.Claimed, Me, At(10, 40)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 45)),
            E(TaskEventKind.Completed, Me, At(10, 45)));

        Assert.Equal(20 * 60L, OnlyDuration(Run([task])));
    }

    [Fact]
    public void RenewClaimDoesNotRestartTheSegment()
    {
        var task = Task(
            At(10, 20),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.Claimed, Me, At(10, 10)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 20)),
            E(TaskEventKind.Completed, Me, At(10, 20)));

        Assert.Equal(20 * 60L, OnlyDuration(Run([task])));
    }

    [Fact]
    public void APauseWithTheTaskInHandIsDiscounted()
    {
        ProductivityAvailabilityChange[] availability =
        [
            new(Me, At(8, 0), OperatorAvailabilityState.Available),
            new(Me, At(10, 10), OperatorAvailabilityState.Paused),
            new(Me, At(10, 25), OperatorAvailabilityState.Available),
        ];

        Assert.Equal(25 * 60L, OnlyDuration(Run([Worked(Me, At(10, 0), At(10, 40))], availability: availability)));
    }

    [Fact]
    public void OffShiftWithTheTaskInHandIsDiscounted()
    {
        ProductivityAvailabilityChange[] availability =
        [
            new(Me, At(8, 0), OperatorAvailabilityState.Available),
            new(Me, At(10, 30), OperatorAvailabilityState.OffShift),
            new(Me, At(10, 35), OperatorAvailabilityState.Available),
        ];

        Assert.Equal(35 * 60L, OnlyDuration(Run([Worked(Me, At(10, 0), At(10, 40))], availability: availability)));
    }

    [Fact]
    public void ThePauseBeforeTheWindowCountsFromItsStart()
    {
        // Ya estaba en pausa al reclamar: el estado sale del último cambio anterior al tramo.
        ProductivityAvailabilityChange[] availability =
        [
            new(Me, At(9, 30), OperatorAvailabilityState.Paused),
            new(Me, At(10, 10), OperatorAvailabilityState.Available),
        ];

        Assert.Equal(20 * 60L, OnlyDuration(Run([Worked(Me, At(10, 0), At(10, 30))], availability: availability)));
    }

    [Fact]
    public void WithoutAvailabilityHistoryNothingIsDiscounted()
    {
        // La pausa de otra persona no es mía.
        ProductivityAvailabilityChange[] availability =
        [
            new(Other, At(10, 5), OperatorAvailabilityState.Paused),
            new(Other, At(10, 25), OperatorAvailabilityState.Available),
        ];

        Assert.Equal(30 * 60L, OnlyDuration(Run([Worked(Me, At(10, 0), At(10, 30))], availability: availability)));
    }

    [Fact]
    public void TheAvailabilityWindowGoesFromTheFirstSegmentStartToTheLastSegmentEnd()
    {
        // §5.3: el Assigned de las 9:00 no abre tramo, así que no estira la ventana hacia atrás.
        var first = Task(
            At(10, 20),
            [TaskLineStatus.Done],
            E(TaskEventKind.Assigned, Supervisor, At(9, 0)),
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 20)),
            E(TaskEventKind.Completed, Me, At(10, 20)));
        var second = Task(
            At(11, 30),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Other, At(11, 0)),
            E(TaskEventKind.LeaseExpired, null, At(11, 10)),
            E(TaskEventKind.LeaseResumed, Other, At(11, 20)),
            E(TaskEventKind.LineConfirmed, Other, At(11, 30)),
            E(TaskEventKind.Completed, Other, At(11, 30)));

        Assert.Equal((At(10, 0), At(11, 30)), ProductivityCalculator.AvailabilityWindow([first, second]));
    }

    [Fact]
    public void WithoutSegmentsThereIsNoAvailabilityWindow()
    {
        var closedBySystem = Task(At(10, 20), [TaskLineStatus.Short], E(TaskEventKind.Completed, null, At(10, 20)));

        Assert.Null(ProductivityCalculator.AvailabilityWindow([closedBySystem]));
        Assert.Null(ProductivityCalculator.AvailabilityWindow([]));
    }

    [Fact]
    public void AScanBeforeTheClaimNeverGivesANegativeSegment()
    {
        // El celular escaneó con la hora atrasada: el cierre trae una hora anterior al reclamo (guardado después).
        var task = Task(
            At(9, 58),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(9, 58), recordedAt: At(10, 1)),
            E(TaskEventKind.Completed, Me, At(9, 58), recordedAt: At(10, 1)));

        var result = Run([task]);

        Assert.Equal(0L, OnlyDuration(result));
        Assert.Equal(new ProductivityFiguresDto(1, 0, 0), result.Mine);
    }

    [Fact]
    public void ANightShiftTaskBelongsToTheShiftDay()
    {
        // La Noche del martes, 22:00–06:00: lo terminado el miércoles a la 01:30 es del martes (decisión 3).
        ProductivityShift[] shifts = [new(Me, Tuesday, At(22, 0), At(6, 0, 2))];
        var task = Worked(Me, At(1, 20, 2), At(1, 30, 2));

        Assert.Single(Run([task], shifts, from: Tuesday).Completed);
        Assert.Empty(Run([task], shifts, from: Wednesday).Completed);
    }

    [Fact]
    public void ATaskOutsideAnyShiftBelongsToItsLocalDate()
    {
        var lateTuesday = Worked(Me, At(23, 40), At(23, 50));
        var earlyWednesday = Worked(Me, At(0, 5, 2), At(0, 10, 2));

        Assert.Equal(lateTuesday.TaskId, Assert.Single(Run([lateTuesday, earlyWednesday], from: Tuesday).Completed).TaskId);
        Assert.Equal(earlyWednesday.TaskId, Assert.Single(Run([lateTuesday, earlyWednesday], from: Wednesday).Completed).TaskId);
    }

    [Fact]
    public void TheWarehouseAverageNeedsThreePeopleBesidesMe()
    {
        // D-6 (decisión del owner, 2026-12-02): 3 personas además de quien consulta; con la persona, 4.
        ProductivityTask[] three =
        [
            Worked(Me, At(10, 0), At(10, 10)),
            Worked(Other, At(10, 0), At(10, 20)),
            Worked(Third, At(10, 0), At(10, 30)),
        ];

        Assert.Null(Run(three).WarehouseAverage);
        Assert.NotNull(Run([.. three, Worked(Fourth, At(10, 0), At(10, 40))]).WarehouseAverage);
    }

    [Fact]
    public void WithoutTasksOfMyOwnTheAverageStillNeedsThreeOthers()
    {
        ProductivityTask[] others = [Worked(Other, At(10, 0), At(10, 20)), Worked(Third, At(10, 0), At(10, 30))];

        Assert.Null(Run(others).WarehouseAverage);
        Assert.NotNull(Run([.. others, Worked(Fourth, At(10, 0), At(10, 40))]).WarehouseAverage);
    }

    [Fact]
    public void TheAverageRatesArePooled()
    {
        ProductivityTask[] tasks =
        [
            Worked(Me, At(10, 0), At(10, 10)),
            Worked(Other, At(10, 0), At(10, 50), lines: 9),
            Worked(Third, At(10, 0), At(10, 10), lines: 2),
            Worked(Third, At(11, 0), At(11, 10), lines: 2),
            Worked(Fourth, At(10, 0), At(10, 20)),
        ];

        var result = Run(tasks);

        // 5 tareas / 4 personas = 1,25 → 0; 15 líneas en 100 min = 9 por hora → 10 (el promedio de los promedios sería otro);
        // 100 min / 5 tareas = 20. Las cifras del promedio van en múltiplos de 5; las mías no.
        Assert.Equal(new ProductivityFiguresDto(0, 10, 20), result.WarehouseAverage);
        Assert.Equal(new ProductivityFiguresDto(1, 6, 10), result.Mine);
    }

    [Fact]
    public void TheAverageIsRoundedToFivesAwayFromZero()
    {
        ProductivityTask[] tasks =
        [
            Worked(Me, At(10, 0), At(10, 10)),
            Worked(Other, At(10, 0), At(10, 10)),
            Worked(Third, At(10, 0), At(10, 15)),
            Worked(Fourth, At(10, 0), At(10, 15)),
        ];

        // 50 min / 4 tareas = 12,5 → 15 (al par daría 10); 4 líneas en 50 min = 4,8 por hora → 5; 1 tarea por persona → 0.
        Assert.Equal(new ProductivityFiguresDto(0, 5, 15), Run(tasks).WarehouseAverage);
    }

    [Fact]
    public void RoundingIsAwayFromZero()
    {
        var task = Task(
            At(10, 10).AddSeconds(30),
            [TaskLineStatus.Done],
            E(TaskEventKind.Claimed, Me, At(10, 0)),
            E(TaskEventKind.LineConfirmed, Me, At(10, 10).AddSeconds(30)),
            E(TaskEventKind.Completed, Me, At(10, 10).AddSeconds(30)));

        // 10,5 min por tarea → 11 (al par daría 10); 1 línea en 10,5 min = 5,71 por hora → 6.
        Assert.Equal(new ProductivityFiguresDto(1, 6, 11), Run([task]).Mine);
    }

    [Fact]
    public void TheListIsNewestFirstAndCutAtOneHundred()
    {
        var tasks = Enumerable.Range(0, 101).Select(index => Worked(Me, At(8, 0).AddMinutes(index), At(8, 0).AddMinutes(index).AddSeconds(30))).ToList();

        var result = Run(tasks);

        Assert.Equal(101, result.Mine.TasksCompleted);
        Assert.Equal(ProductivityCalculator.ListLimit, result.Completed.Count);
        Assert.True(result.CompletedTruncated);
        Assert.Equal(tasks[^1].TaskId, result.Completed[0].TaskId);
        Assert.Equal(tasks[1].TaskId, result.Completed[^1].TaskId);
    }

    [Fact]
    public void WeekRunsFromMonday()
    {
        // Jueves 2026-12-03 10:00 en Bogotá: la semana es lunes 30 a jueves 3. El lunes, sólo el lunes.
        Assert.Equal((Monday, new DateOnly(2026, 12, 3)), ProductivityPeriods.Resolve(ProductivityPeriod.Week, null, At(10, 0, 3), Bogota));
        Assert.Equal((Monday, Monday), ProductivityPeriods.Resolve(ProductivityPeriod.Week, null, At(10, 0).AddDays(-1), Bogota));

        var sunday = Worked(Me, At(22, 0).AddDays(-2), At(22, 10).AddDays(-2));
        var monday = Worked(Me, At(8, 0).AddDays(-1), At(8, 10).AddDays(-1));
        var thursday = Worked(Me, At(8, 0, 3), At(8, 10, 3));

        var week = Run([sunday, monday, thursday], from: Monday, to: new DateOnly(2026, 12, 3));

        Assert.Equal([thursday.TaskId, monday.TaskId], week.Completed.Select(item => item.TaskId));
    }

    [Fact]
    public void TodayIsTheOpenShiftDay()
    {
        var open = new ProductivityShift(Me, Tuesday, At(22, 0), null);

        Assert.Equal((Tuesday, Tuesday), ProductivityPeriods.Resolve(ProductivityPeriod.Today, open, At(1, 30, 2), Bogota));
    }

    [Fact]
    public void TodayIsTheShiftThatEndedToday()
    {
        // «Ver mi día» a las 06:10 tras la Noche del martes muestra el martes; un turno que terminó ayer ya no manda.
        var night = new ProductivityShift(Me, Tuesday, At(22, 0), At(6, 0, 2));
        var morning = new ProductivityShift(Me, Tuesday, At(6, 0), At(14, 0));

        Assert.Equal((Tuesday, Tuesday), ProductivityPeriods.Resolve(ProductivityPeriod.Today, night, At(6, 10, 2), Bogota));
        Assert.Equal((Wednesday, Wednesday), ProductivityPeriods.Resolve(ProductivityPeriod.Today, morning, At(9, 0, 2), Bogota));
    }

    [Fact]
    public void TodayWithoutAShiftIsTheLocalDate() =>
        // Martes 21:00 en Bogotá ya es miércoles en UTC (02:00Z): manda la fecha de Bogotá.
        Assert.Equal((Tuesday, Tuesday), ProductivityPeriods.Resolve(ProductivityPeriod.Today, null, At(21, 0), Bogota));
}
