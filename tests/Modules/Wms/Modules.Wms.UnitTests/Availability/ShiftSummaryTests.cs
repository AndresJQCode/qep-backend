using Modules.Wms.Domain.Availability;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.1 (D-7): el resumen del último turno sale del historial de disponibilidad y de las tareas cerradas.</summary>
public sealed class ShiftSummaryTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    private static ShiftChange At(int minutes, OperatorAvailabilityState state) => new(Start.AddMinutes(minutes), state);

    [Fact]
    public void AnOpenShiftRunsUntilNowAndSubtractsItsPauses()
    {
        var history = new[]
        {
            At(0, OperatorAvailabilityState.Available),
            At(60, OperatorAvailabilityState.Paused),
            At(90, OperatorAvailabilityState.Available),
            At(200, OperatorAvailabilityState.Paused),
        };

        var summary = ShiftSummary.Compute(Start, null, Start.AddMinutes(210), history, tasksCompleted: 7);

        Assert.Equal(Start, summary.StartedAt);
        Assert.Null(summary.EndedAt);
        Assert.Equal(7, summary.TasksCompleted);
        Assert.Equal(40 * 60, summary.PausedSeconds);
        Assert.Equal(170 * 60, summary.WorkedSeconds);
    }

    [Fact]
    public void AClosedShiftStopsAtItsEnd()
    {
        var end = Start.AddMinutes(480);
        var history = new[]
        {
            At(0, OperatorAvailabilityState.Available),
            At(240, OperatorAvailabilityState.Paused),
            At(300, OperatorAvailabilityState.Available),
            At(480, OperatorAvailabilityState.OffShift),
        };

        var summary = ShiftSummary.Compute(Start, end, Start.AddMinutes(900), history, tasksCompleted: 3);

        Assert.Equal(end, summary.EndedAt);
        Assert.Equal(60 * 60, summary.PausedSeconds);
        Assert.Equal(420 * 60, summary.WorkedSeconds);
    }

    [Fact]
    public void ChangingThePauseReasonKeepsCountingThePause()
    {
        var history = new[]
        {
            At(0, OperatorAvailabilityState.Available),
            At(10, OperatorAvailabilityState.Paused),
            At(20, OperatorAvailabilityState.Paused),
            At(30, OperatorAvailabilityState.Available),
        };

        var summary = ShiftSummary.Compute(Start, null, Start.AddMinutes(40), history, tasksCompleted: 0);

        Assert.Equal(20 * 60, summary.PausedSeconds);
        Assert.Equal(20 * 60, summary.WorkedSeconds);
    }

    [Fact]
    public void LeavingWhilePausedEndsThePauseAtTheEnd()
    {
        var end = Start.AddMinutes(100);
        var history = new[]
        {
            At(0, OperatorAvailabilityState.Available),
            At(70, OperatorAvailabilityState.Paused),
            At(100, OperatorAvailabilityState.OffShift),
        };

        var summary = ShiftSummary.Compute(Start, end, end, history, tasksCompleted: 0);

        Assert.Equal(30 * 60, summary.PausedSeconds);
        Assert.Equal(70 * 60, summary.WorkedSeconds);
    }

    [Fact]
    public void HistoryOutsideTheShiftDoesNotCount()
    {
        var history = new[]
        {
            new ShiftChange(Start.AddMinutes(-120), OperatorAvailabilityState.Paused),
            At(0, OperatorAvailabilityState.Available),
        };

        var summary = ShiftSummary.Compute(Start, null, Start.AddMinutes(30), history, tasksCompleted: 0);

        Assert.Equal(0, summary.PausedSeconds);
        Assert.Equal(30 * 60, summary.WorkedSeconds);
    }

    [Fact]
    public void AClockThatWentBackwardsNeverGivesNegativeSeconds()
    {
        var summary = ShiftSummary.Compute(Start, null, Start.AddMinutes(-5), [At(0, OperatorAvailabilityState.Available)], tasksCompleted: 0);

        Assert.Equal(0, summary.WorkedSeconds);
        Assert.Equal(0, summary.PausedSeconds);
    }
}
