using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.6: el turno del operario copia lo que resolvió el calculador al abrir, conserva su fin (D-5) y se cierra una
/// sola vez con su motivo.</summary>
public sealed class OperatorShiftTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Member = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Warehouse = Guid.Parse("01900000-0000-7000-8000-0000000000aa");
    private static readonly Guid ScheduleShift = Guid.Parse("01900000-0000-7000-8000-0000000000bb");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 11, 10, 0, TimeSpan.Zero);

    private static OpenedShift Morning() =>
        new(ScheduleShift, "Mañana", new TimeOnly(6, 0), new TimeOnly(14, 0), new DateOnly(2026, 12, 1),
            new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), ShiftEndKind.Schedule, false);

    private static OpenedShift OutOfSchedule() =>
        new(null, null, null, null, new DateOnly(2026, 12, 1), Start.AddHours(10), ShiftEndKind.MaxDuration, true);

    [Fact]
    public void OpeningCopiesTheResolvedShift()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);

        Assert.NotEqual(Guid.Empty, shift.Id);
        Assert.Equal((Tenant, Member, Warehouse), (shift.TenantId, shift.MemberId, shift.WarehouseId));
        Assert.Equal(((Guid?)ScheduleShift, "Mañana", new DateOnly(2026, 12, 1)), (shift.ScheduleShiftId, shift.ShiftName, shift.BusinessDay));
        Assert.Equal(Start, shift.StartedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), shift.ScheduledEndsAt);
        Assert.Equal(shift.ScheduledEndsAt, shift.EndsAt);
        Assert.Equal((ShiftEndKind.Schedule, false, 0), (shift.EndKind, shift.OutOfSchedule, shift.ExtendedMinutes));
        Assert.True(shift.IsOpen);
        Assert.Null(shift.EndedAt);
        Assert.Null(shift.EndReason);
    }

    [Fact]
    public void OutOfScheduleKeepsTheMarkAndNoName()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start);

        Assert.Equal(((Guid?)null, (string?)null, true, ShiftEndKind.MaxDuration), (shift.ScheduleShiftId, shift.ShiftName, shift.OutOfSchedule, shift.EndKind));
    }

    [Fact]
    public void ClosesAtAddsTheGraceOnlyForScheduleAndWarnsFifteenMinutesBefore()
    {
        var morning = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var outside = OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), morning.ClosesAt(30));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 15, 0, TimeSpan.Zero), morning.WarnAt(30));
        Assert.Equal(Start.AddHours(10), outside.ClosesAt(30));
        Assert.False(morning.IsDue(new DateTimeOffset(2026, 12, 1, 19, 29, 59, TimeSpan.Zero), 30));
        Assert.True(morning.IsDue(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), 30));
    }

    [Fact]
    public void ClosingRecordsTheReason()
    {
        var shift = OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start);
        var at = new DateTimeOffset(2026, 12, 1, 19, 31, 0, TimeSpan.Zero);

        Assert.True(shift.Close(at, ShiftEndReason.ShiftEnd));
        Assert.False(shift.Close(at.AddMinutes(5), ShiftEndReason.Operator));

        Assert.False(shift.IsOpen);
        Assert.Equal(((DateTimeOffset?)at, (ShiftEndReason?)ShiftEndReason.ShiftEnd), (shift.EndedAt, shift.EndReason));
    }

    [Fact]
    public void TheAutomaticReasonFollowsHowTheEndWasFixed()
    {
        Assert.Equal(ShiftEndReason.ShiftEnd, OperatorShift.Open(Tenant, Member, Warehouse, Morning(), Start).AutomaticEndReason);
        Assert.Equal(ShiftEndReason.MaxDuration, OperatorShift.Open(Tenant, Member, Warehouse, OutOfSchedule(), Start).AutomaticEndReason);
    }
}
